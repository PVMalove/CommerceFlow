using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using ProductsFlow.Catalog.Application.OwnerProjection;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Infrastructure;
using ProductsFlow.Catalog.Infrastructure.Persistence;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Identity.Host.Api;
using ProductsFlow.Identity.Domain.Aggregates;
using ProductsFlow.Identity.Domain.ValueObjects;
using ProductsFlow.Identity.Host.KeycloakWorker;
using ProductsFlow.Identity.Infrastructure.Deactivation;
using ProductsFlow.Identity.Keycloak;
using ProductsFlow.Identity.Infrastructure.Reactivation;
using ProductsFlow.Identity.Infrastructure.Transactions;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.TestSupport.Containers;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>Проверяет согласованную реактивацию в Identity и Keycloak, grace-window после ретраев отзыва и HTTP API.</summary>
public sealed class IdentityKeycloakReactivationIntegrationTests
{
    /// <summary>Небезопасная конфигурация блокирует Admin REST реактивации без сетевого вызова.</summary>
    [Fact]
    public async Task InsecureReactivationConfigurationFailsClosedAsync()
    {
        const string authority = "http://sso.example.test/realms/productsflow";
        using var provider = new ServiceCollection().AddLogging().AddIdentityKeycloakRevocation(options =>
        {
            options.Authority = authority;
            options.RevocationClientSecret = "fixture";
        }).BuildServiceProvider();

        var activator = provider.GetRequiredService<IKeycloakAccountActivator>();
        Assert.Equal(KeycloakRevocationFailure.AccessDenied,
            await activator.EnableAsync(authority, Guid.NewGuid(), Guid.NewGuid(), default));
    }

    /// <summary>Сбой Keycloak и откат финального коммита не активируют профиль преждевременно, а повтор завершает операцию и открывает Catalog.</summary>
    [Fact]
    public async Task RetriesReactivationAfterKeycloakFailureAndFinalCommitRollbackAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql("identity");
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await IdentitySqlMigrations.ApplyAsync(source);
        await ExecuteAsync(source, "CREATE DATABASE catalog");
        var catalogConnection = new NpgsqlConnectionStringBuilder(postgres.GetConnectionString())
            { Database = "catalog" }.ConnectionString;
        await using (var catalogDb = new CatalogDbContext(
                         new DbContextOptionsBuilder<CatalogDbContext>().UseNpgsql(catalogConnection).Options))
        {
            await catalogDb.Database.MigrateAsync();
        }

        var (admin, user) = await CreateUsersAsync(source);
        var subject = await IdentityKeycloakRevocationFixture.LinkAsync(source, user);
        await CompleteDeactivationAsync(source, admin, user);

        var reactivationService = new IdentityReactivationService(source);
        var requested = await reactivationService.RequestAsync(user, admin);
        Assert.True(requested.IsSuccess);
        var operation = requested.Value;
        Assert.Equal(operation, (await reactivationService.RequestAsync(user, admin)).Value);
        Assert.False((await ReadUserAsync(source, user)).IsActive);

        var time = new TestClock();
        using var keycloak = new TestKeycloak(subject, user) { Enabled = false, FailEnable = true };
        using var revoker = new KeycloakAccountRevoker(new HttpClient(keycloak), new()
        {
            Authority = IdentityKeycloakRevocationFixture.Issuer,
            RevocationClientSecret = "fixture"
        });
        var jobs = new KeycloakReactivationJobs(source, revoker, time);
        var operations = new IdentityReactivationOperations(source);

        Assert.True(await jobs.RunOnceAsync());
        Assert.False(keycloak.Enabled);
        Assert.Equal(1, keycloak.EnableCalls);
        Assert.False(await jobs.RunOnceAsync());
        var failed = (await operations.ReadAsync(admin, user, operation)).Value;
        Assert.Null(failed.KeycloakEnabledAt);
        Assert.Null(failed.CompletedAt);
        Assert.Equal("keycloak_unavailable", failed.KeycloakFailure);
        Assert.False((await ReadUserAsync(source, user)).IsActive);

        keycloak.FailEnable = false;
        await ExecuteAsync(source, """
            CREATE FUNCTION fail_reactivation_completion() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW.event_type = 'user.activated.v1' THEN RAISE EXCEPTION 'test rollback'; END IF;
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER fail_reactivation_completion BEFORE INSERT ON outbox_messages
            FOR EACH ROW EXECUTE FUNCTION fail_reactivation_completion();
            """);
        time.Advance();
        await Assert.ThrowsAsync<DbUpdateException>(() => jobs.RunOnceAsync());
        Assert.True(keycloak.Enabled);
        Assert.Equal(2, keycloak.EnableCalls);
        var rolledBack = (await operations.ReadAsync(admin, user, operation)).Value;
        Assert.Null(rolledBack.KeycloakEnabledAt);
        Assert.Null(rolledBack.CompletedAt);
        Assert.False((await ReadUserAsync(source, user)).IsActive);

        await ExecuteAsync(source, "DROP TRIGGER fail_reactivation_completion ON outbox_messages");
        time.Advance();
        Assert.True(await jobs.RunOnceAsync());
        Assert.False(await jobs.RunOnceAsync());
        Assert.Equal(2, keycloak.EnableCalls); // Skips redundant PUT because Keycloak already reports enabled=true.
        var completed = (await operations.ReadAsync(admin, user, operation)).Value;
        Assert.NotNull(completed.KeycloakEnabledAt);
        Assert.NotNull(completed.CompletedAt);
        Assert.True(completed.CompletedAt >= completed.KeycloakEnabledAt);
        Assert.Null(completed.KeycloakFailure);

        var activeUser = await ReadUserAsync(source, user);
        Assert.True(activeUser.IsActive);
        Assert.Null(activeUser.PendingReactivationId);
        await using var count = source.CreateCommand("SELECT count(*) FROM outbox_messages WHERE event_type = 'user.activated.v1'");
        Assert.Equal(1L, await count.ExecuteScalarAsync());

        // Project deactivation then activation into Catalog and verify owner becomes active again.
        await using var catalogServices = new ServiceCollection().AddCatalogInfrastructure(catalogConnection).BuildServiceProvider();
        var proof = new OwnerBarrierProof(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        var handler = new ApplyIdentityEventHandler(catalogServices.GetRequiredService<ICatalogUnitOfWorkFactory>(), new(), proof);
        var deactivatedEvent = await ReadEventAsync(source, "user.deactivated.v1");
        Assert.True((await handler.Handle(new(deactivatedEvent), CancellationToken.None)).IsSuccess);
        var activatedEvent = await ReadEventAsync(source, "user.activated.v1");
        Assert.True((await handler.Handle(new(activatedEvent), CancellationToken.None)).IsSuccess);

        await using var catalogProbe = NpgsqlDataSource.Create(catalogConnection);
        await using var checkOwner = catalogProbe.CreateCommand("SELECT is_active FROM owner_read_model WHERE user_id = @id");
        checkOwner.Parameters.AddWithValue("id", user);
        Assert.Equal(true, await checkOwner.ExecuteScalarAsync());
    }

    /// <summary>Отсутствующая или противоречивая привязка оставляет пользователя неактивным без записи в Keycloak.</summary>
    [Fact]
    public async Task MissingAndMismatchedBindingsKeepUserInactiveWithoutWritingToKeycloakAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await IdentitySqlMigrations.ApplyAsync(source);
        var (admin, user) = await CreateUsersAsync(source);
        await CompleteDeactivationWithoutLinkAsync(source, admin, user);

        var operation = (await new IdentityReactivationService(source).RequestAsync(user, admin)).Value;
        var time = new TestClock();
        using var keycloak = new TestKeycloak(Guid.NewGuid(), Guid.NewGuid()) { Enabled = false };
        using var revoker = new KeycloakAccountRevoker(new HttpClient(keycloak), new()
        {
            Authority = IdentityKeycloakRevocationFixture.Issuer,
            RevocationClientSecret = "fixture"
        });
        var jobs = new KeycloakReactivationJobs(source, revoker, time);
        var operations = new IdentityReactivationOperations(source);

        Assert.True(await jobs.RunOnceAsync());
        Assert.Equal(0, keycloak.NetworkCalls);
        Assert.Equal("binding_missing", (await operations.ReadAsync(admin, user, operation)).Value.KeycloakFailure);
        Assert.False((await ReadUserAsync(source, user)).IsActive);

        keycloak.Subject = await IdentityKeycloakRevocationFixture.LinkAsync(source, user);
        time.Advance();
        Assert.True(await jobs.RunOnceAsync());
        Assert.Equal(0, keycloak.EnableCalls);
        Assert.Equal("binding_mismatch", (await operations.ReadAsync(admin, user, operation)).Value.KeycloakFailure);
        Assert.False((await ReadUserAsync(source, user)).IsActive);

        keycloak.BoundUser = user;
        time.Advance();
        Assert.True(await jobs.RunOnceAsync());
        Assert.Equal(1, keycloak.EnableCalls);
        Assert.True(keycloak.Enabled);
        Assert.NotNull((await operations.ReadAsync(admin, user, operation)).Value.CompletedAt);
        Assert.True((await ReadUserAsync(source, user)).IsActive);
    }

    /// <summary>Выдерживает grace-window после ретраев отзыва и не позволяет истёкшей аренде перезаписать завершённую реактивацию.</summary>
    [Fact]
    public async Task WaitsOutGraceWindowAfterRetriedDeactivationAndProtectsExpiredLeaseAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await IdentitySqlMigrations.ApplyAsync(source);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var (admin, user) = await CreateUsersAsync(source);
        var subject = await IdentityKeycloakRevocationFixture.LinkAsync(source, user, timeout.Token);

        // Complete a deactivation that required a retry (keycloak_attempts > 1).
        var deactivation = (await new IdentityDeactivationService(source).RequestAsync(user, admin, timeout.Token)).Value;
        var proof = new OwnerBarrierProof(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        Assert.True(await new CatalogBarrierConfirmationHandler(source, proof)
            .ApplyConfirmationAsync(Confirmed(proof, user, deactivation), timeout.Token));
        var revocationClock = new TestClock();
        using var keycloak = new TestKeycloak(subject, user) { Enabled = true, FailLogout = true };
        using var revoker = new KeycloakAccountRevoker(new HttpClient(keycloak), new()
        {
            Authority = IdentityKeycloakRevocationFixture.Issuer,
            RevocationClientSecret = "fixture"
        });
        var revocations = new KeycloakRevocationJobs(source, revoker, revocationClock);
        Assert.True(await revocations.RunOnceAsync(timeout.Token)); // Attempt 1 fails logout
        keycloak.FailLogout = false;
        revocationClock.Advance();
        Assert.True(await revocations.RunOnceAsync(timeout.Token)); // Attempt 2 succeeds

        // Request reactivation immediately: grace window (+30s) must defer Keycloak enable.
        var reactivation = (await new IdentityReactivationService(source).RequestAsync(user, admin, timeout.Token)).Value;
        var clock = new TestClock();
        var stale = new PausedActivator();
        var staleJobs = new KeycloakReactivationJobs(source, stale, clock);
        Assert.False(await staleJobs.RunOnceAsync(timeout.Token)); // Deferred by grace window!
        Assert.Equal(0, keycloak.EnableCalls);

        // After grace window passes, Worker A claims and stalls; after lease expires, Worker B completes cleanly.
        clock.Advance(TimeSpan.FromSeconds(35));
        var staleTask = staleJobs.RunOnceAsync(timeout.Token);
        await stale.Entered.Task.WaitAsync(timeout.Token);
        var current = new KeycloakReactivationJobs(source, revoker, clock);
        Assert.False(await current.RunOnceAsync(timeout.Token)); // Lease still held by Worker A.

        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.True(await current.RunOnceAsync(timeout.Token)); // Worker B takes over and completes.
        stale.Release.TrySetResult();
        Assert.True(await staleTask);

        var completed = (await new IdentityReactivationOperations(source).ReadAsync(admin, user, reactivation, timeout.Token)).Value;
        Assert.NotNull(completed.CompletedAt);
        Assert.NotNull(completed.KeycloakEnabledAt);
        Assert.Null(completed.KeycloakFailure);
        Assert.True((await ReadUserAsync(source, user)).IsActive);
        Assert.Equal(1, keycloak.EnableCalls);
        Assert.False(await current.RunOnceAsync(timeout.Token));
    }

    /// <summary>Проверяет HTTP API реактивации, взаимное исключение с деактивацией и сохранение истории статуса.</summary>
    [Fact]
    public async Task HttpApiReactivationLifecycleAndMutualExclusionAsync()
    {
        await using var pg = TestInfrastructure.PostgreSql("identity");
        await pg.StartAsync();
        await using var identityDb = NpgsqlDataSource.Create(pg.GetConnectionString());
        await IdentitySqlMigrations.ApplyAsync(identityDb);
        var (adminId, ownerId) = await CreateUsersAsync(identityDb);
        var subject = await IdentityKeycloakRevocationFixture.LinkAsync(identityDb, ownerId);

        await using var oidc = new TestRealm();
        await oidc.StartAsync();
        var builder = CreateHost();
        builder.Configuration["ConnectionStrings:Identity"] = pg.GetConnectionString();
        builder.Configuration["Keycloak:Authority"] = oidc.Issuer;
        builder.Services.AddIdentityApi(builder.Configuration, allowLoopbackHttp: true);
        await using var identity = builder.Build();
        identity.MapIdentityApi();
        await identity.StartAsync();

        using var http = new HttpClient { BaseAddress = new Uri(identity.Urls.Single()) };
        var adminToken = oidc.Token(adminId, "identity-api");
        var ownerAdminAudToken = oidc.Token(ownerId, "identity-api");
        var ownerProfileToken = oidc.Token(ownerId, "identity-profile");
        var activatePath = $"/api/v1/users/{ownerId:D}/activate";
        var deactivatePath = $"/api/v1/users/{ownerId:D}/deactivate";

        // AuthN/AuthZ and conflict checks
        using var anon = await SendAsync(http, HttpMethod.Patch, activatePath, null);
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);
        using var wrongAud = await SendAsync(http, HttpMethod.Patch, activatePath, oidc.Token(adminId, "identity-profile"));
        Assert.Equal(HttpStatusCode.Unauthorized, wrongAud.StatusCode);
        using var nonAdmin = await SendAsync(http, HttpMethod.Patch, activatePath, ownerAdminAudToken);
        Assert.Equal(HttpStatusCode.Forbidden, nonAdmin.StatusCode);
        using var alreadyActive = await SendAsync(http, HttpMethod.Patch, activatePath, adminToken);
        Assert.Equal(HttpStatusCode.Conflict, alreadyActive.StatusCode);

        // Start deactivation -> activate must be rejected with 409 deactivation_pending
        using var deactReq = await SendAsync(http, HttpMethod.Patch, deactivatePath, adminToken);
        Assert.Equal(HttpStatusCode.Accepted, deactReq.StatusCode);
        var deactOpId = (await DataAsync(deactReq)).GetProperty("operation_id").GetGuid();
        using var duringDeact = await SendAsync(http, HttpMethod.Patch, activatePath, adminToken);
        Assert.Equal(HttpStatusCode.Conflict, duringDeact.StatusCode);

        // Complete deactivation
        var proof = new OwnerBarrierProof(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        Assert.True(await new CatalogBarrierConfirmationHandler(identityDb, proof)
            .ApplyConfirmationAsync(Confirmed(proof, ownerId, deactOpId)));
        Assert.True(await IdentityKeycloakRevocationFixture.AcknowledgeAsync(identityDb));

        // Request coordinated reactivation -> 202 Accepted + Location + no-store + idempotent repeat
        using var accepted = await SendAsync(http, HttpMethod.Patch, activatePath, adminToken);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        Assert.True(accepted.Headers.CacheControl!.NoStore);
        var reactOpId = (await DataAsync(accepted)).GetProperty("operation_id").GetGuid();
        var location = accepted.Headers.Location!.OriginalString;
        using var repeated = await SendAsync(http, HttpMethod.Patch, activatePath, adminToken);
        Assert.Equal(HttpStatusCode.Accepted, repeated.StatusCode);
        Assert.Equal(location, repeated.Headers.Location!.OriginalString);

        // While pending: deactivate returns 409, /me still shows is_active=false, status is pending, foreign user gets 404
        using var deactDuringReact = await SendAsync(http, HttpMethod.Patch, deactivatePath, adminToken);
        Assert.Equal(HttpStatusCode.Conflict, deactDuringReact.StatusCode);
        using var mePending = await SendAsync(http, HttpMethod.Get, "/api/v1/users/me", ownerProfileToken);
        Assert.False((await DataAsync(mePending)).GetProperty("is_active").GetBoolean());
        using var pendingStatus = await SendAsync(http, HttpMethod.Get, location, adminToken);
        var pendingData = await DataAsync(pendingStatus);
        Assert.Equal("pending", pendingData.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, pendingData.GetProperty("keycloak_enabled_at").ValueKind);
        Assert.True(pendingStatus.Headers.CacheControl!.NoStore);
        using var foreign = await SendAsync(http, HttpMethod.Get,
            $"/api/v1/users/{adminId:D}/reactivation-operations/{reactOpId:D}", adminToken);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

        // Worker enables Keycloak -> status becomes completed, /me becomes active, repeat activate returns 409
        using var keycloak = new TestKeycloak(subject, ownerId) { Enabled = false };
        using var revoker = new KeycloakAccountRevoker(new HttpClient(keycloak), new()
        {
            Authority = IdentityKeycloakRevocationFixture.Issuer,
            RevocationClientSecret = "fixture"
        });
        Assert.True(await new KeycloakReactivationJobs(identityDb, revoker, new TestClock()).RunOnceAsync());
        using var completedStatus = await SendAsync(http, HttpMethod.Get, location, adminToken);
        var completedData = await DataAsync(completedStatus);
        Assert.Equal("completed", completedData.GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, completedData.GetProperty("keycloak_enabled_at").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, completedData.GetProperty("completed_at").ValueKind);
        using var meActive = await SendAsync(http, HttpMethod.Get, "/api/v1/users/me", ownerProfileToken);
        Assert.True((await DataAsync(meActive)).GetProperty("is_active").GetBoolean());
        using var reactivateAgain = await SendAsync(http, HttpMethod.Patch, activatePath, adminToken);
        Assert.Equal(HttpStatusCode.Conflict, reactivateAgain.StatusCode);

        // Historical reactivation status stays completed even after a subsequent deactivation
        using var secondDeact = await SendAsync(http, HttpMethod.Patch, deactivatePath, adminToken);
        Assert.Equal(HttpStatusCode.Accepted, secondDeact.StatusCode);
        using var historical = await SendAsync(http, HttpMethod.Get, location, adminToken);
        Assert.Equal("completed", (await DataAsync(historical)).GetProperty("status").GetString());

        await identity.StopAsync();
    }

    private static async Task<(Guid Admin, Guid User)> CreateUsersAsync(NpgsqlDataSource source)
    {
        var admin = User.Register(Email.Create("react-admin@example.test").Value, "test-hash");
        Assert.True(admin.ChangeRole(Role.Admin).IsSuccess);
        var user = User.Register(Email.Create("react-user@example.test").Value, "test-hash");
        await using var unit = await PostgresIdentityUnitOfWork.BeginAsync(source);
        await unit.Users.AddAsync(admin);
        await unit.Users.AddAsync(user);
        await unit.CommitAsync();
        return (admin.Id, user.Id);
    }

    private static async Task CompleteDeactivationAsync(NpgsqlDataSource source, Guid admin, Guid user)
    {
        var operation = (await new IdentityDeactivationService(source).RequestAsync(user, admin)).Value;
        var proof = new OwnerBarrierProof(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        Assert.True(await new CatalogBarrierConfirmationHandler(source, proof)
            .ApplyConfirmationAsync(Confirmed(proof, user, operation)));
        Assert.True(await IdentityKeycloakRevocationFixture.AcknowledgeAsync(source));
    }

    private static async Task CompleteDeactivationWithoutLinkAsync(NpgsqlDataSource source, Guid admin, Guid user)
    {
        var operation = (await new IdentityDeactivationService(source).RequestAsync(user, admin)).Value;
        var proof = new OwnerBarrierProof(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        Assert.True(await new CatalogBarrierConfirmationHandler(source, proof)
            .ApplyConfirmationAsync(Confirmed(proof, user, operation)));
        // Mark deactivation completed without creating a Keycloak link so reactivation sees binding_missing.
        await ExecuteAsync(source, $"""
            UPDATE identity_deactivation_operations
            SET keycloak_revoked_at = requested_at, completed_at = requested_at
            WHERE id = '{operation:D}';
            UPDATE users SET pending_deactivation_id = NULL WHERE id = '{user:D}';
            """);
    }

    private static async Task<User> ReadUserAsync(NpgsqlDataSource source, Guid id)
    {
        await using var unit = await PostgresIdentityUnitOfWork.BeginAsync(source);
        return (await unit.Users.GetByIdAsync(id))!;
    }

    private static IncomingEvent Confirmed(OwnerBarrierProof proof, Guid user, Guid operation) => new(
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            user_id = user, operation_id = operation, identity_version = 42, proof = proof.Sign(user, operation, 42)
        }), "22", OwnerBarrierProof.EventType, OwnerBarrierProof.ConfirmationQueue, new Dictionary<string, string>());

    private static async Task<IncomingEvent> ReadEventAsync(NpgsqlDataSource source, string type)
    {
        await using var command = source.CreateCommand(
            "SELECT id, payload::text FROM outbox_messages WHERE event_type = @type ORDER BY id DESC LIMIT 1");
        command.Parameters.AddWithValue("type", type);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return new IncomingEvent(Encoding.UTF8.GetBytes(reader.GetString(1)),
            reader.GetInt64(0).ToString(System.Globalization.CultureInfo.InvariantCulture),
            type, type, new Dictionary<string, string>());
    }

    private static async Task ExecuteAsync(NpgsqlDataSource source, string sql)
    {
        await using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }

    private static WebApplicationBuilder CreateHost()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        return builder;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, string? token)
    {
        using var request = new HttpRequestMessage(method, path);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
    }

    private sealed class PausedActivator : IKeycloakAccountActivator
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<KeycloakRevocationFailure?> EnableAsync(string issuer, Guid subject, Guid userId,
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
        internal void Advance(TimeSpan? delta = null) => now = now.Add(delta ?? TimeSpan.FromMinutes(10));
    }

    private sealed class TestKeycloak(Guid subject, Guid boundUser) : HttpMessageHandler
    {
        private const string RealmPath = "/prefix/admin/realms/productsflow";
        internal Guid Subject { get; set; } = subject;
        internal Guid BoundUser { get; set; } = boundUser;
        internal bool Enabled { get; set; }
        internal bool FailLogout { get; set; }
        internal bool FailEnable { get; set; }
        internal int NetworkCalls { get; private set; }
        internal int EnableCalls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            NetworkCalls++;
            var uri = request.RequestUri!;
            Assert.Equal("sso.example.test", uri.Host);
            if (uri.AbsolutePath == "/prefix/realms/productsflow/protocol/openid-connect/token")
            {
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
                var next = data.RootElement.GetProperty("enabled").GetBoolean();
                if (next)
                {
                    EnableCalls++;
                    if (FailEnable)
                    {
                        return new(HttpStatusCode.ServiceUnavailable);
                    }
                }

                Enabled = next;
                return new(HttpStatusCode.NoContent);
            }

            if (uri.AbsolutePath == userPath + "/logout" && request.Method == HttpMethod.Post)
            {
                return new(FailLogout ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.NoContent);
            }

            if (uri.AbsolutePath == userPath + "/consents" && request.Method == HttpMethod.Get)
            {
                return Json(Array.Empty<object>());
            }

            throw new InvalidOperationException($"Unexpected request: {request.Method} {uri}");
        }

        private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    }

    private sealed class TestRealm : IAsyncDisposable
    {
        private readonly RSA rsa = RSA.Create(2048);
        private readonly ConcurrentDictionary<Guid, Guid> subjects = new();
        private WebApplication? app;
        internal string Issuer => app!.Urls.Single() + "/realms/productsflow";

        internal string Token(Guid actor, string audience)
        {
            var now = DateTime.UtcNow;
            var claims = new List<Claim>
            {
                new("sub", subjects.GetOrAdd(actor, static _ => Guid.NewGuid()).ToString("D")),
                new("jti", Guid.NewGuid().ToString("D")),
                new("typ", "Bearer"),
                new("azp", audience == "identity-profile" ? "catalog-api" : "identity-admin-web"),
                new("iat", new DateTimeOffset(now).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ClaimValueTypes.Integer64),
                new("pf_user_id", actor.ToString("D"))
            };
            var token = new JwtSecurityToken(Issuer, audience, claims, now.AddSeconds(-5), now.AddMinutes(2),
                new SigningCredentials(new RsaSecurityKey(rsa) { KeyId = "realm-key" }, SecurityAlgorithms.RsaSha256));
            return new JwtSecurityTokenHandler().WriteToken(token);
        }

        internal async Task StartAsync()
        {
            app = CreateHost().Build();
            app.MapGet("/realms/productsflow/.well-known/openid-configuration", () =>
                Results.Json(new { issuer = Issuer, jwks_uri = Issuer + "/protocol/openid-connect/certs" }));
            app.MapGet("/realms/productsflow/protocol/openid-connect/certs", () =>
            {
                var key = rsa.ExportParameters(false);
                return Results.Json(new
                {
                    keys = new[] { new { kty = "RSA", use = "sig", alg = "RS256", kid = "realm-key",
                        n = Base64UrlEncoder.Encode(key.Modulus!), e = Base64UrlEncoder.Encode(key.Exponent!) } }
                });
            });
            await app.StartAsync();
        }

        public async ValueTask DisposeAsync()
        {
            if (app is not null)
            {
                await app.DisposeAsync();
            }

            rsa.Dispose();
        }
    }
}
