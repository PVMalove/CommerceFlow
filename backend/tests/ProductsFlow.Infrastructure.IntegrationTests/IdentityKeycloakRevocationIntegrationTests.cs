using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Identity.Domain.Aggregates;
using ProductsFlow.Identity.Domain.ValueObjects;
using ProductsFlow.Identity.Host.KeycloakWorker;
using ProductsFlow.Identity.Infrastructure.Deactivation;
using ProductsFlow.Identity.Keycloak;
using ProductsFlow.Identity.Infrastructure.Transactions;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.TestSupport.Containers;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>Проверяет durable-отзыв, расхождение привязок и безопасные повторы Admin REST API.</summary>
public sealed class IdentityKeycloakRevocationIntegrationTests
{
    /// <summary>Небезопасная конфигурация блокирует Admin REST, сохраняя возможность запустить Identity Worker.</summary>
    [Fact]
    public async Task InsecureRevocationConfigurationFailsClosedAsync()
    {
        const string authority = "http://sso.example.test/realms/productsflow";
        using var provider = new ServiceCollection().AddLogging().AddIdentityKeycloakRevocation(options =>
        {
            options.Authority = authority;
            options.RevocationClientSecret = "fixture";
        }).BuildServiceProvider();

        var revoker = provider.GetRequiredService<IKeycloakAccountRevoker>();
        Assert.Equal(KeycloakRevocationFailure.AccessDenied,
            await revoker.RevokeAsync(authority, Guid.NewGuid(), Guid.NewGuid(), default));
    }

    /// <summary>Отзыв читает offline-сессии потоком при ограниченном буфере обычных HTTP-ответов.</summary>
    [Fact]
    public async Task RevokesOfflineSessionListLargerThanResponseBufferAsync()
    {
        var subject = Guid.NewGuid();
        var user = Guid.NewGuid();
        using var keycloak = new TestKeycloak(subject, user);
        keycloak.OfflineSessions.UnionWith(Enumerable.Range(0, 40).Select(index => $"offline-session_{index}"));
        using var revoker = new KeycloakAccountRevoker(new HttpClient(keycloak) { MaxResponseContentBufferSize = 2048 }, new()
        {
            Authority = IdentityKeycloakRevocationFixture.Issuer,
            RevocationClientSecret = "fixture"
        });

        Assert.Null(await revoker.RevokeAsync(IdentityKeycloakRevocationFixture.Issuer, subject, user, default));
        Assert.Empty(keycloak.OfflineSessions);
        Assert.Equal(41, keycloak.OfflineDeleteCalls);
    }

    /// <summary>Частичный отзыв и откат после ответа Keycloak не завершают операцию без надёжной фиксации.</summary>
    [Fact]
    public async Task RetriesLogoutAndOfflineRevocationAfterPartialFailureAndFailedCommitAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await IdentitySqlMigrations.ApplyAsync(source);
        var (admin, user) = await CreateUsersAsync(source);
        var subject = await IdentityKeycloakRevocationFixture.LinkAsync(source, user);
        var operation = (await new IdentityDeactivationService(source).RequestAsync(user, admin)).Value;
        var proof = new OwnerBarrierProof(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        var catalogMessage = Confirmed(proof, user, operation);
        var catalog = new CatalogBarrierConfirmationHandler(source, proof);
        Assert.True(await catalog.ApplyConfirmationAsync(catalogMessage));
        Assert.False(await catalog.ApplyConfirmationAsync(catalogMessage));

        var time = new TestClock();
        using var keycloak = new TestKeycloak(subject, user) { FailLogout = true, FailOfflineDelete = true };
        using var revoker = new KeycloakAccountRevoker(new HttpClient(keycloak), new()
        {
            Authority = IdentityKeycloakRevocationFixture.Issuer,
            RevocationClientSecret = "fixture"
        });
        var jobs = new KeycloakRevocationJobs(source, revoker, time);
        Assert.True(await jobs.RunOnceAsync());
        Assert.False(keycloak.Enabled);
        Assert.Equal(1, keycloak.DisableCalls);
        Assert.Equal(1, keycloak.LogoutCalls);
        Assert.False(await jobs.RunOnceAsync());
        var operations = new IdentityDeactivationOperations(source);
        var delayed = (await operations.ReadAsync(admin, user, operation)).Value;
        Assert.NotNull(delayed.CatalogCommittedAt);
        Assert.Null(delayed.KeycloakRevokedAt);
        Assert.Equal("keycloak_unavailable", delayed.KeycloakFailure);
        Assert.Null(delayed.CompletedAt);

        keycloak.FailLogout = false;
        time.Advance();
        Assert.True(await jobs.RunOnceAsync());
        Assert.Equal(1, keycloak.DisableCalls);
        Assert.Equal(2, keycloak.LogoutCalls);
        Assert.Equal(1, keycloak.OfflineDeleteCalls);
        Assert.NotEmpty(keycloak.OfflineSessions);
        Assert.Null((await operations.ReadAsync(admin, user, operation)).Value.CompletedAt);

        keycloak.FailOfflineDelete = false;
        await ExecuteAsync(source, """
            CREATE FUNCTION fail_keycloak_completion() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW.event_type = 'user.deactivated.v1' THEN RAISE EXCEPTION 'test rollback'; END IF;
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER fail_keycloak_completion BEFORE INSERT ON outbox_messages
            FOR EACH ROW EXECUTE FUNCTION fail_keycloak_completion();
            """);
        time.Advance();
        await Assert.ThrowsAsync<DbUpdateException>(() => jobs.RunOnceAsync());
        Assert.Empty(keycloak.OfflineSessions);
        Assert.Equal(1, keycloak.DisableCalls);
        var rolledBack = (await operations.ReadAsync(admin, user, operation)).Value;
        Assert.Null(rolledBack.KeycloakRevokedAt);
        Assert.Null(rolledBack.CompletedAt);

        await ExecuteAsync(source, "DROP TRIGGER fail_keycloak_completion ON outbox_messages");
        time.Advance();
        var restarted = new KeycloakRevocationJobs(source, revoker, time);
        Assert.True(await restarted.RunOnceAsync());
        Assert.False(await jobs.RunOnceAsync());
        var completed = (await operations.ReadAsync(admin, user, operation)).Value;
        Assert.NotNull(completed.CompletedAt);
        Assert.NotNull(completed.KeycloakRevokedAt);
        Assert.True(completed.CompletedAt >= completed.CatalogCommittedAt);
        Assert.True(completed.CompletedAt >= completed.KeycloakRevokedAt);
        Assert.Null(completed.KeycloakFailure);
        Assert.Equal(1, keycloak.DisableCalls);
        Assert.Equal(4, keycloak.LogoutCalls);
        Assert.Equal(2, keycloak.OfflineDeleteCalls);
        Assert.False(await catalog.ApplyConfirmationAsync(catalogMessage));
        await using var count = source.CreateCommand("SELECT count(*) FROM outbox_messages WHERE event_type = 'user.deactivated.v1'");
        Assert.Equal(1L, await count.ExecuteScalarAsync());
    }

    /// <summary>Не затрагивает постороннюю учётную запись при отсутствующей или противоречивой привязке.</summary>
    [Fact]
    public async Task MissingAndMismatchedBindingsRemainPendingWithoutWritingToKeycloakAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await IdentitySqlMigrations.ApplyAsync(source);
        var (admin, user) = await CreateUsersAsync(source);
        var operation = (await new IdentityDeactivationService(source).RequestAsync(user, admin)).Value;
        var time = new TestClock();
        using var keycloak = new TestKeycloak(Guid.NewGuid(), Guid.NewGuid());
        using var revoker = new KeycloakAccountRevoker(new HttpClient(keycloak), new()
        {
            Authority = IdentityKeycloakRevocationFixture.Issuer,
            RevocationClientSecret = "fixture"
        });
        var jobs = new KeycloakRevocationJobs(source, revoker, time);
        var operations = new IdentityDeactivationOperations(source);
        Assert.True(await jobs.RunOnceAsync());
        Assert.Equal(0, keycloak.NetworkCalls);
        Assert.Equal("binding_missing", (await operations.ReadAsync(admin, user, operation)).Value.KeycloakFailure);

        keycloak.Subject = await IdentityKeycloakRevocationFixture.LinkAsync(source, user);
        time.Advance();
        Assert.True(await jobs.RunOnceAsync());
        Assert.Equal(0, keycloak.DisableCalls);
        Assert.Equal(0, keycloak.LogoutCalls);
        Assert.Equal("binding_mismatch", (await operations.ReadAsync(admin, user, operation)).Value.KeycloakFailure);

        keycloak.BoundUser = user;
        time.Advance();
        Assert.True(await jobs.RunOnceAsync());
        var keycloakOnly = (await operations.ReadAsync(admin, user, operation)).Value;
        Assert.NotNull(keycloakOnly.KeycloakRevokedAt);
        Assert.Null(keycloakOnly.CatalogCommittedAt);
        Assert.Null(keycloakOnly.CompletedAt);
        var proof = new OwnerBarrierProof(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        Assert.True(await new CatalogBarrierConfirmationHandler(source, proof)
            .ApplyConfirmationAsync(Confirmed(proof, user, operation)));
        Assert.NotNull((await operations.ReadAsync(admin, user, operation)).Value.CompletedAt);
    }

    /// <summary>Запоздалый результат истёкшей аренды не перезаписывает завершённую операцию.</summary>
    [Fact]
    public async Task ExpiredLeaseCannotOverwriteAnotherWorkersSuccessfulRevocationAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await IdentitySqlMigrations.ApplyAsync(source);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var (admin, user) = await CreateUsersAsync(source);
        var subject = await IdentityKeycloakRevocationFixture.LinkAsync(source, user, timeout.Token);
        var operation = (await new IdentityDeactivationService(source).RequestAsync(user, admin, timeout.Token)).Value;
        var proof = new OwnerBarrierProof(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        Assert.True(await new CatalogBarrierConfirmationHandler(source, proof)
            .ApplyConfirmationAsync(Confirmed(proof, user, operation), timeout.Token));

        var time = new TestClock();
        var stale = new PausedRevoker();
        var staleJob = new KeycloakRevocationJobs(source, stale, time).RunOnceAsync(timeout.Token);
        await stale.Entered.Task.WaitAsync(timeout.Token);
        using var keycloak = new TestKeycloak(subject, user);
        using var revoker = new KeycloakAccountRevoker(new HttpClient(keycloak), new()
        {
            Authority = IdentityKeycloakRevocationFixture.Issuer,
            RevocationClientSecret = "fixture"
        });
        var current = new KeycloakRevocationJobs(source, revoker, time);
        Assert.False(await current.RunOnceAsync(timeout.Token));
        time.Advance();
        Assert.True(await current.RunOnceAsync(timeout.Token));
        stale.Release.TrySetResult();
        Assert.True(await staleJob);

        var completed = (await new IdentityDeactivationOperations(source).ReadAsync(admin, user, operation, timeout.Token)).Value;
        Assert.NotNull(completed.CompletedAt);
        Assert.Null(completed.KeycloakFailure);
        Assert.False(await current.RunOnceAsync(timeout.Token));
    }

    private static async Task<(Guid Admin, Guid User)> CreateUsersAsync(NpgsqlDataSource source)
    {
        var admin = User.Register(Email.Create("revoke-admin@example.test").Value, "test-hash");
        Assert.True(admin.ChangeRole(Role.Admin).IsSuccess);
        var user = User.Register(Email.Create("revoke-user@example.test").Value, "test-hash");
        await using var unit = await PostgresIdentityUnitOfWork.BeginAsync(source);
        await unit.Users.AddAsync(admin);
        await unit.Users.AddAsync(user);
        await unit.CommitAsync();
        return (admin.Id, user.Id);
    }

    private static IncomingEvent Confirmed(OwnerBarrierProof proof, Guid user, Guid operation) => new(
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            user_id = user, operation_id = operation, identity_version = 42, proof = proof.Sign(user, operation, 42)
        }), "22", OwnerBarrierProof.EventType, OwnerBarrierProof.ConfirmationQueue, new Dictionary<string, string>());

    private static async Task ExecuteAsync(NpgsqlDataSource source, string sql)
    {
        await using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class PausedRevoker : IKeycloakAccountRevoker
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<KeycloakRevocationFailure?> RevokeAsync(string issuer, Guid subject, Guid userId,
            CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return KeycloakRevocationFailure.Unavailable;
        }
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow.AddSeconds(1);

        public override DateTimeOffset GetUtcNow() => now;

        internal void Advance() => now = now.AddMinutes(10);
    }

    private sealed class TestKeycloak(Guid subject, Guid boundUser) : HttpMessageHandler
    {
        private const string RealmPath = "/prefix/admin/realms/productsflow";
        private readonly Guid offlineClient = Guid.NewGuid();
        internal Guid Subject { get; set; } = subject;
        internal Guid BoundUser { get; set; } = boundUser;
        internal bool Enabled { get; private set; } = true;
        internal bool FailLogout { get; set; }
        internal bool FailOfflineDelete { get; set; }
        internal int NetworkCalls { get; private set; }
        internal int DisableCalls { get; private set; }
        internal int LogoutCalls { get; private set; }
        internal int OfflineDeleteCalls { get; private set; }
        internal HashSet<string> OfflineSessions { get; } = ["offline_2Jqp4D-8efZ_4r"];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            NetworkCalls++;
            var uri = request.RequestUri!;
            Assert.Equal("sso.example.test", uri.Host);
            if (uri.AbsolutePath == "/prefix/realms/productsflow/protocol/openid-connect/token")
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                var form = await request.Content!.ReadAsStringAsync(cancellationToken);
                Assert.Contains("grant_type=client_credentials", form);
                Assert.Contains("scope=kc-admin-api", form);
                return Json(new { access_token = "fixture-service-token" });
            }

            Assert.Equal("fixture-service-token", request.Headers.Authorization!.Parameter);
            var userPath = $"{RealmPath}/users/{Subject:D}";
            if (uri.AbsolutePath == userPath && request.Method == HttpMethod.Get)
            {
                return Json(new { id = Subject, enabled = Enabled, attributes = new { pf_user_id = new[] { BoundUser } } });
            }

            if (uri.AbsolutePath == userPath && request.Method == HttpMethod.Put)
            {
                using var data = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                Assert.False(data.RootElement.GetProperty("enabled").GetBoolean());
                Enabled = false;
                DisableCalls++;
                return new(HttpStatusCode.NoContent);
            }

            if (uri.AbsolutePath == userPath + "/logout" && request.Method == HttpMethod.Post)
            {
                Assert.False(Enabled);
                LogoutCalls++;
                return new(FailLogout ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.NoContent);
            }

            if (uri.AbsolutePath == userPath + "/consents" && request.Method == HttpMethod.Get)
            {
                return OfflineSessions.Count == 0
                    ? Json(Array.Empty<object>())
                    : Json(new[] { new { additionalGrants = new[] { new { key = "Offline Token", client = offlineClient } } } });
            }

            if (uri.AbsolutePath == $"{userPath}/offline-sessions/{offlineClient:D}" && request.Method == HttpMethod.Get)
            {
                return Json(OfflineSessions.Select(session => new { id = session, userId = Subject }));
            }

            Assert.Equal(HttpMethod.Delete, request.Method);
            Assert.Equal("?isOffline=true", uri.Query);
            var sessionsPath = $"{RealmPath}/sessions/";
            Assert.StartsWith(sessionsPath, uri.AbsolutePath);
            var session = uri.AbsolutePath[sessionsPath.Length..];
            Assert.Contains(session, OfflineSessions);
            OfflineDeleteCalls++;
            if (FailOfflineDelete)
            {
                return new(HttpStatusCode.ServiceUnavailable);
            }

            OfflineSessions.Remove(session);
            return new(HttpStatusCode.NoContent);
        }

        private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    }
}
