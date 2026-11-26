using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Identity.Host.Api;
using ProductsFlow.Identity.Domain.Aggregates;
using ProductsFlow.Identity.Domain.ValueObjects;
using ProductsFlow.Identity.Host.KeycloakWorker;
using ProductsFlow.Identity.Infrastructure.Deactivation;
using ProductsFlow.Identity.Keycloak;
using ProductsFlow.Identity.Infrastructure.Reconciliation;
using ProductsFlow.Identity.Infrastructure.Transactions;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.TestSupport.Containers;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>Проверяет provisioning привязок Keycloak, сверку pf_user_id/дрейфа и reconciliation исторических деактиваций.</summary>
public sealed class IdentityKeycloakReconciliationIntegrationTests
{
    /// <summary>Небезопасная конфигурация блокирует Admin REST инспекции без сетевого вызова.</summary>
    [Fact]
    public async Task InsecureInspectorConfigurationFailsClosedAsync()
    {
        const string authority = "http://sso.example.test/realms/productsflow";
        using var provider = new ServiceCollection().AddLogging().AddIdentityKeycloakRevocation(options =>
        {
            options.Authority = authority;
            options.RevocationClientSecret = "fixture";
        }).BuildServiceProvider();

        var inspector = provider.GetRequiredService<IKeycloakAccountInspector>();
        var (profile, failure) = await inspector.InspectAsync(authority, Guid.NewGuid(), Guid.NewGuid(), default);
        Assert.Null(profile);
        Assert.Equal(KeycloakRevocationFailure.AccessDenied, failure);
    }

    /// <summary>Provisioning проверяет доверенный issuer, уникальность и неизменность привязки и пробуждает операции с binding_missing.</summary>
    [Fact]
    public async Task ProvisioningEnforcesUniquenessImmutabilityAndWakesPendingBindingMissingAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await IdentitySqlMigrations.ApplyAsync(source);
        var admin = await CreateUserAsync(source, "prov-admin@example.test", Role.Admin);
        var userA = await CreateUserAsync(source, "prov-a@example.test");
        var userB = await CreateUserAsync(source, "prov-b@example.test");
        var userC = await CreateUserAsync(source, "prov-c@example.test");
        var deletedUser = await CreateUserAsync(source, "prov-del@example.test");
        await using (var unit = await PostgresIdentityUnitOfWork.BeginAsync(source))
        {
            var stored = await unit.Users.GetForUpdateAsync(deletedUser);
            Assert.True(stored!.Delete().IsSuccess);
            await unit.Users.SaveAsync(stored);
            await unit.CommitAsync();
        }

        var links = new IdentityKeycloakLinkService(source);
        var issuer = IdentityKeycloakRevocationFixture.Issuer;
        var subjectA = Guid.NewGuid();
        var subjectB = Guid.NewGuid();
        var subjectC = Guid.NewGuid();

        Assert.Equal("invalid_keycloak_link", (await links.ProvisionAsync(userA, issuer + "-other", subjectA, admin, issuer)).Error.Code);
        Assert.Equal("invalid_keycloak_link", (await links.ProvisionAsync(userA, issuer, Guid.Empty, admin, issuer)).Error.Code);
        Assert.Equal("user_deleted", (await links.ProvisionAsync(deletedUser, issuer, subjectB, admin, issuer)).Error.Code);

        var first = await links.ProvisionAsync(userA, issuer, subjectA, admin, issuer);
        Assert.True(first.IsSuccess);
        Assert.True(first.Value.Created);
        Assert.NotNull(first.Value.ReconciliationId);

        var repeat = await links.ProvisionAsync(userA, issuer, subjectA, admin, issuer);
        Assert.True(repeat.IsSuccess);
        Assert.False(repeat.Value.Created);
        Assert.Equal(first.Value.ReconciliationId, repeat.Value.ReconciliationId);

        Assert.Equal("keycloak_link_conflict", (await links.ProvisionAsync(userA, issuer, subjectB, admin, issuer)).Error.Code);
        Assert.Equal("keycloak_subject_already_linked", (await links.ProvisionAsync(userB, issuer, subjectA, admin, issuer)).Error.Code);

        // UserC enters deactivation without a link -> hits binding_missing with backoff; provisioning must wake it immediately.
        var deactOp = (await new IdentityDeactivationService(source).RequestAsync(userC, admin)).Value;
        var proof = new OwnerBarrierProof(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        Assert.True(await new CatalogBarrierConfirmationHandler(source, proof)
            .ApplyConfirmationAsync(Confirmed(proof, userC, deactOp)));

        var clock = new TestClock();
        using var keycloak = new MultiUserKeycloak();
        keycloak.Add(subjectC, userC, enabled: true);
        using var revoker = new KeycloakAccountRevoker(new HttpClient(keycloak), new()
        {
            Authority = issuer, RevocationClientSecret = "fixture"
        });
        var revocationJobs = new KeycloakRevocationJobs(source, revoker, clock);
        Assert.True(await revocationJobs.RunOnceAsync()); // Fails with binding_missing and schedules backoff.
        Assert.False(await revocationJobs.RunOnceAsync()); // In backoff window.

        var woke = await links.ProvisionAsync(userC, issuer, subjectC, admin, issuer);
        Assert.True(woke.IsSuccess);
        Assert.Null(woke.Value.ReconciliationId); // Does not create a competing reconciliation during active deactivation.
        // Without advancing the clock past backoff, the wakeup timestamp allows immediate pickup (clock is 1s ahead of DB time).
        Assert.True(await revocationJobs.RunOnceAsync());
        Assert.False(keycloak.IsEnabled(subjectC));
        var completed = (await new IdentityDeactivationOperations(source).ReadAsync(admin, userC, deactOp)).Value;
        Assert.NotNull(completed.CompletedAt);
        Assert.NotNull(completed.KeycloakRevokedAt);
    }

    /// <summary>Сверка фиксирует дрейф отключённого профиля в Keycloak без авто-включения и ставит verified_at после проверки pf_user_id.</summary>
    [Fact]
    public async Task ReconciliationDetectsDisabledDriftWithoutAutoEnablingAndVerifiesBindingAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await IdentitySqlMigrations.ApplyAsync(source);
        var admin = await CreateUserAsync(source, "drift-admin@example.test", Role.Admin);
        var user = await CreateUserAsync(source, "drift-user@example.test");
        var subject = Guid.NewGuid();
        var issuer = IdentityKeycloakRevocationFixture.Issuer;

        var links = new IdentityKeycloakLinkService(source);
        var provisioned = (await links.ProvisionAsync(user, issuer, subject, admin, issuer)).Value;
        var recId = provisioned.ReconciliationId!.Value;
        Assert.Null(provisioned.Link.VerifiedAt);

        var clock = new TestClock();
        using var keycloak = new MultiUserKeycloak();
        keycloak.Add(subject, Guid.NewGuid(), enabled: false); // Wrong pf_user_id first.
        using var revoker = new KeycloakAccountRevoker(new HttpClient(keycloak), new()
        {
            Authority = issuer, RevocationClientSecret = "fixture"
        });
        var jobs = new KeycloakReconciliationJobs(source, revoker, revoker, clock);
        var reconciliations = new IdentityKeycloakReconciliationService(source);

        Assert.True(await jobs.RunOnceAsync());
        var mismatch = (await reconciliations.ReadAsync(admin, user, recId)).Value;
        Assert.Null(mismatch.CompletedAt);
        Assert.Equal("binding_mismatch", mismatch.KeycloakFailure);
        Assert.Equal(0, keycloak.WriteCalls);
        Assert.Null((await links.ReadAsync(admin, user)).Value.VerifiedAt);

        // Fix pf_user_id while profile stays disabled in Keycloak (emergency kill-switch) -> must NOT auto-enable!
        keycloak.SetBoundUser(subject, user);
        clock.Advance();
        Assert.True(await jobs.RunOnceAsync());
        var drift = (await reconciliations.ReadAsync(admin, user, recId)).Value;
        Assert.NotNull(drift.CompletedAt);
        Assert.Equal("keycloak_disabled_drift", drift.Outcome);
        Assert.Null(drift.KeycloakFailure);
        Assert.Equal(0, keycloak.WriteCalls);
        Assert.False(keycloak.IsEnabled(subject));
        Assert.NotNull((await links.ReadAsync(admin, user)).Value.VerifiedAt);

        await using (var auditCount = source.CreateCommand(
            "SELECT count(*) FROM user_audit_logs WHERE user_id = @id AND action = 'keycloak_disabled_drift'"))
        {
            auditCount.Parameters.AddWithValue("id", user);
            Assert.Equal(1L, await auditCount.ExecuteScalarAsync());
        }

        // Enable in Keycloak and re-run reconciliation -> in_sync.
        keycloak.SetEnabled(subject, true);
        var secondRecId = (await reconciliations.RequestAsync(user, admin)).Value;
        Assert.NotEqual(recId, secondRecId);
        Assert.True(await jobs.RunOnceAsync());
        var inSync = (await reconciliations.ReadAsync(admin, user, secondRecId)).Value;
        Assert.NotNull(inSync.CompletedAt);
        Assert.Equal("in_sync", inSync.Outcome);
        Assert.Equal(0, keycloak.WriteCalls);
    }

    /// <summary>Пакетная сверка исторических деактиваций отбирает только неактивных и удалённых без подтверждённого отзыва Keycloak.</summary>
    [Fact]
    public async Task HistoricalDeactivationBatchReconcilesOnlyUnrevokedInactiveAndDeletedUsersAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await IdentitySqlMigrations.ApplyAsync(source);
        var admin = await CreateUserAsync(source, "hist-admin@example.test", Role.Admin);
        var activeUser = await CreateUserAsync(source, "hist-active@example.test");
        var alreadyRevokedUser = await CreateUserAsync(source, "hist-revoked@example.test");
        var historicalInactive = await CreateUserAsync(source, "hist-inactive@example.test");
        var historicalDeleted = await CreateUserAsync(source, "hist-deleted@example.test");

        var activeSub = await IdentityKeycloakRevocationFixture.LinkAsync(source, activeUser);
        var revokedSub = await IdentityKeycloakRevocationFixture.LinkAsync(source, alreadyRevokedUser);
        var inactiveSub = await IdentityKeycloakRevocationFixture.LinkAsync(source, historicalInactive);
        var deletedSub = await IdentityKeycloakRevocationFixture.LinkAsync(source, historicalDeleted);

        // Complete modern two-barrier deactivation for alreadyRevokedUser.
        var op = (await new IdentityDeactivationService(source).RequestAsync(alreadyRevokedUser, admin)).Value;
        var proof = new OwnerBarrierProof(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        Assert.True(await new CatalogBarrierConfirmationHandler(source, proof)
            .ApplyConfirmationAsync(Confirmed(proof, alreadyRevokedUser, op)));
        Assert.True(await IdentityKeycloakRevocationFixture.AcknowledgeAsync(source));

        // Simulate pre-006 historical deactivation (inactive without keycloak_revoked_at) and historical deletion.
        await ExecuteAsync(source, $"UPDATE users SET is_active = false WHERE id = '{historicalInactive:D}'");
        await using (var unit = await PostgresIdentityUnitOfWork.BeginAsync(source))
        {
            var del = await unit.Users.GetForUpdateAsync(historicalDeleted);
            Assert.True(del!.Delete().IsSuccess);
            await unit.Users.SaveAsync(del);
            await unit.CommitAsync();
        }

        var reconciliations = new IdentityKeycloakReconciliationService(source);
        var firstBatch = (await reconciliations.EnqueueHistoricalDeactivationsAsync(admin, limit: 50)).Value;
        Assert.Equal(2, firstBatch.EnqueuedCount);
        Assert.Equal(2, firstBatch.ReconciliationIds.Count);

        // Idempotent while pending.
        var secondBatch = (await reconciliations.EnqueueHistoricalDeactivationsAsync(admin, limit: 50)).Value;
        Assert.Equal(0, secondBatch.EnqueuedCount);

        using var keycloak = new MultiUserKeycloak();
        keycloak.Add(activeSub, activeUser, enabled: true);
        keycloak.Add(revokedSub, alreadyRevokedUser, enabled: false);
        keycloak.Add(inactiveSub, historicalInactive, enabled: true, offlineSessions: ["hist_off_1"]);
        keycloak.Add(deletedSub, historicalDeleted, enabled: true, offlineSessions: ["del_off_1"]);

        using var revoker = new KeycloakAccountRevoker(new HttpClient(keycloak), new()
        {
            Authority = IdentityKeycloakRevocationFixture.Issuer,
            RevocationClientSecret = "fixture"
        });
        var jobs = new KeycloakReconciliationJobs(source, revoker, revoker, new TestClock());
        Assert.True(await jobs.RunOnceAsync());
        Assert.True(await jobs.RunOnceAsync());
        Assert.False(await jobs.RunOnceAsync());

        Assert.True(keycloak.IsEnabled(activeSub));
        Assert.False(keycloak.IsEnabled(inactiveSub));
        Assert.Empty(keycloak.OfflineSessions(inactiveSub));
        Assert.False(keycloak.IsEnabled(deletedSub));
        Assert.Empty(keycloak.OfflineSessions(deletedSub));

        foreach (var recId in firstBatch.ReconciliationIds)
        {
            var userId = await ScalarAsync<Guid>(source,
                $"SELECT user_id FROM identity_keycloak_reconciliations WHERE id = '{recId:D}'");
            var state = (await reconciliations.ReadAsync(admin, userId, recId)).Value;
            Assert.Equal("revoked", state.Outcome);
            Assert.NotNull(state.CompletedAt);
        }

        // Idempotent after completion.
        var thirdBatch = (await reconciliations.EnqueueHistoricalDeactivationsAsync(admin, limit: 50)).Value;
        Assert.Equal(0, thirdBatch.EnqueuedCount);
    }

    /// <summary>Проверяет HTTP API provisioning привязок, одиночной и пакетной сверки с OIDC-авторизацией.</summary>
    [Fact]
    public async Task HttpApiProvisioningAndReconciliationLifecycleAsync()
    {
        await using var pg = TestInfrastructure.PostgreSql("identity");
        await pg.StartAsync();
        await using var identityDb = NpgsqlDataSource.Create(pg.GetConnectionString());
        await IdentitySqlMigrations.ApplyAsync(identityDb);
        var adminId = await CreateUserAsync(identityDb, "api-prov-admin@example.test", Role.Admin);
        var ownerId = await CreateUserAsync(identityDb, "api-prov-owner@example.test");
        var historicalId = await CreateUserAsync(identityDb, "api-prov-hist@example.test");
        var ownerSubject = Guid.NewGuid();
        var historicalSubject = Guid.NewGuid();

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
        var ownerToken = oidc.Token(ownerId, "identity-api");
        var linkPath = $"/api/v1/users/{ownerId:D}/keycloak-link";

        // AuthN/AuthZ and validation checks
        using var anon = await SendAsync(http, HttpMethod.Get, linkPath, null);
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);
        using var nonAdmin = await SendAsync(http, HttpMethod.Get, linkPath, ownerToken);
        Assert.Equal(HttpStatusCode.Forbidden, nonAdmin.StatusCode);
        using var missing = await SendAsync(http, HttpMethod.Get, linkPath, adminToken);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var badIssuer = await SendAsync(http, HttpMethod.Put, linkPath, adminToken,
            new { issuer = "https://untrusted.example.test/realms/other", subject = ownerSubject });
        Assert.Equal(HttpStatusCode.BadRequest, badIssuer.StatusCode);

        // Provision link -> 201 Created + auto reconciliation_id; repeat -> 200 OK; different subject -> 409 Conflict
        using var created = await SendAsync(http, HttpMethod.Put, linkPath, adminToken,
            new { issuer = oidc.Issuer, subject = ownerSubject });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.True(created.Headers.CacheControl!.NoStore);
        var createdData = await DataAsync(created);
        var autoRecId = createdData.GetProperty("reconciliation_id").GetGuid();
        Assert.Equal(JsonValueKind.Null, createdData.GetProperty("verified_at").ValueKind);

        using var idempotent = await SendAsync(http, HttpMethod.Put, linkPath, adminToken,
            new { issuer = oidc.Issuer, subject = ownerSubject });
        Assert.Equal(HttpStatusCode.OK, idempotent.StatusCode);
        Assert.Equal(autoRecId, (await DataAsync(idempotent)).GetProperty("reconciliation_id").GetGuid());

        using var conflict = await SendAsync(http, HttpMethod.Put, linkPath, adminToken,
            new { issuer = oidc.Issuer, subject = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        // Run reconciliation worker against trusted test issuer -> verified_at set and outcome=in_sync
        using var keycloak = new MultiUserKeycloak(new Uri(oidc.Issuer).Host, "");
        keycloak.Add(ownerSubject, ownerId, enabled: true);
        using var revoker = new KeycloakAccountRevoker(new HttpClient(keycloak), new()
        {
            Authority = oidc.Issuer, RevocationClientSecret = "fixture"
        });
        var jobs = new KeycloakReconciliationJobs(identityDb, revoker, revoker, new TestClock());
        Assert.True(await jobs.RunOnceAsync());

        using var readLink = await SendAsync(http, HttpMethod.Get, linkPath, adminToken);
        Assert.NotEqual(JsonValueKind.Null, (await DataAsync(readLink)).GetProperty("verified_at").ValueKind);
        using var readRec = await SendAsync(http, HttpMethod.Get,
            $"/api/v1/users/{ownerId:D}/keycloak-reconciliations/{autoRecId:D}", adminToken);
        var recData = await DataAsync(readRec);
        Assert.Equal("completed", recData.GetProperty("status").GetString());
        Assert.Equal("in_sync", recData.GetProperty("outcome").GetString());

        // Manual single-user reconciliation -> 202 Accepted + idempotent repeat
        using var manual1 = await SendAsync(http, HttpMethod.Post, $"/api/v1/users/{ownerId:D}/keycloak-reconciliations", adminToken);
        Assert.Equal(HttpStatusCode.Accepted, manual1.StatusCode);
        using var manual2 = await SendAsync(http, HttpMethod.Post, $"/api/v1/users/{ownerId:D}/keycloak-reconciliations", adminToken);
        Assert.Equal(manual1.Headers.Location, manual2.Headers.Location);

        // Batch historical deactivations endpoint
        await ExecuteAsync(identityDb, $"""
            UPDATE users SET is_active = false WHERE id = '{historicalId:D}';
            INSERT INTO identity_keycloak_links (user_id, issuer, subject)
            VALUES ('{historicalId:D}', '{oidc.Issuer}', '{historicalSubject:D}');
            """);
        using var batch = await SendAsync(http, HttpMethod.Post,
            "/api/v1/keycloak/reconciliations/historical-deactivations?limit=25", adminToken);
        Assert.Equal(HttpStatusCode.Accepted, batch.StatusCode);
        var batchData = await DataAsync(batch);
        Assert.Equal(1, batchData.GetProperty("enqueued_count").GetInt32());

        await identity.StopAsync();
    }

    private static async Task<Guid> CreateUserAsync(NpgsqlDataSource source, string email, Role role = Role.User)
    {
        var user = User.Register(Email.Create(email).Value, "test-hash");
        if (role != Role.User)
        {
            Assert.True(user.ChangeRole(role).IsSuccess);
        }

        await using var unit = await PostgresIdentityUnitOfWork.BeginAsync(source);
        await unit.Users.AddAsync(user);
        await unit.CommitAsync();
        return user.Id;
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

    private static async Task<T> ScalarAsync<T>(NpgsqlDataSource source, string sql)
    {
        await using var command = source.CreateCommand(sql);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    private static WebApplicationBuilder CreateHost()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        return builder;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method,
        string path, string? token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow.AddSeconds(1);
        public override DateTimeOffset GetUtcNow() => now;
        internal void Advance(TimeSpan? delta = null) => now = now.Add(delta ?? TimeSpan.FromMinutes(10));
    }

    private sealed class MultiUserKeycloak(string expectedHost = "sso.example.test", string prefix = "/prefix") : HttpMessageHandler
    {
        private readonly Guid offlineClient = Guid.NewGuid();
        private readonly Dictionary<Guid, UserEntry> users = [];
        internal int WriteCalls { get; private set; }

        internal void Add(Guid subject, Guid boundUser, bool enabled, IEnumerable<string>? offlineSessions = null) =>
            users[subject] = new UserEntry(boundUser, enabled, [.. (offlineSessions ?? [])]);

        internal void SetBoundUser(Guid subject, Guid boundUser) => users[subject].BoundUser = boundUser;
        internal void SetEnabled(Guid subject, bool enabled) => users[subject].Enabled = enabled;
        internal bool IsEnabled(Guid subject) => users[subject].Enabled;
        internal IReadOnlyCollection<string> OfflineSessions(Guid subject) => users[subject].OfflineSessions;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Assert.Equal(expectedHost, uri.Host);
            if (uri.AbsolutePath == $"{prefix}/realms/productsflow/protocol/openid-connect/token")
            {
                return Json(new { access_token = "fixture-service-token" });
            }

            Assert.Equal("fixture-service-token", request.Headers.Authorization!.Parameter);
            var realmAdmin = $"{prefix}/admin/realms/productsflow";
            var usersPrefix = realmAdmin + "/users/";
            if (uri.AbsolutePath.StartsWith(usersPrefix, StringComparison.Ordinal))
            {
                var rest = uri.AbsolutePath[usersPrefix.Length..];
                var slash = rest.IndexOf('/');
                var subject = Guid.Parse(slash < 0 ? rest : rest[..slash]);
                var suffix = slash < 0 ? "" : rest[slash..];
                if (!users.TryGetValue(subject, out var entry))
                {
                    return new(HttpStatusCode.NotFound);
                }

                if (suffix == "" && request.Method == HttpMethod.Get)
                {
                    return Json(new { id = subject, enabled = entry.Enabled, attributes = new { pf_user_id = new[] { entry.BoundUser } } });
                }

                if (suffix == "" && request.Method == HttpMethod.Put)
                {
                    WriteCalls++;
                    using var data = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                    entry.Enabled = data.RootElement.GetProperty("enabled").GetBoolean();
                    return new(HttpStatusCode.NoContent);
                }

                if (suffix == "/logout" && request.Method == HttpMethod.Post)
                {
                    WriteCalls++;
                    return new(HttpStatusCode.NoContent);
                }

                if (suffix == "/consents" && request.Method == HttpMethod.Get)
                {
                    return entry.OfflineSessions.Count == 0
                        ? Json(Array.Empty<object>())
                        : Json(new[] { new { additionalGrants = new[] { new { key = "Offline Token", client = offlineClient } } } });
                }

                if (suffix == $"/offline-sessions/{offlineClient:D}" && request.Method == HttpMethod.Get)
                {
                    return Json(entry.OfflineSessions.Select(session => new { id = session, userId = subject }));
                }
            }

            var sessionsPrefix = $"{realmAdmin}/sessions/";
            if (uri.AbsolutePath.StartsWith(sessionsPrefix, StringComparison.Ordinal) && request.Method == HttpMethod.Delete)
            {
                WriteCalls++;
                var session = uri.AbsolutePath[sessionsPrefix.Length..];
                foreach (var entry in users.Values)
                {
                    entry.OfflineSessions.Remove(session);
                }

                return new(HttpStatusCode.NoContent);
            }

            throw new InvalidOperationException($"Unexpected request: {request.Method} {uri}");
        }

        private static HttpResponseMessage Json<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

        private sealed class UserEntry(Guid boundUser, bool enabled, HashSet<string> offlineSessions)
        {
            public Guid BoundUser { get; set; } = boundUser;
            public bool Enabled { get; set; } = enabled;
            public HashSet<string> OfflineSessions { get; } = offlineSessions;
        }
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
                new("azp", "identity-admin-web"),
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
