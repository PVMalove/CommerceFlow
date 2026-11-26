using System.Net;
using System.Security.Cryptography;
using CSharpFunctionalExtensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Identity.Application;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Identity.Application.Deactivation;
using ProductsFlow.Identity.Application.Decorators;
using ProductsFlow.Identity.Host.Api;
using ProductsFlow.Identity.Host.KeycloakWorker;
using ProductsFlow.Identity.Host.Migrator;
using ProductsFlow.Identity.Host.OutboxWorker;
using ProductsFlow.Identity.Infrastructure.Observability;
using ProductsFlow.Identity.Keycloak;
using ProductsFlow.Identity.Persistence.Postgres;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Observability;
using ProductsFlow.Security.Identity.Configuration;
using ProductsFlow.Security.Identity.Tokens;

namespace ProductsFlow.Identity.Infrastructure.Tests;

/// <summary>Тесты Шагов 5–6: Migrator CLI, валидация параметров воркеров, Keycloak fail-closed, Prometheus <c>/metrics</c> и Ops/K8s/Helm/CI Identity.</summary>
public sealed class IdentityHostsAndOpsTests
{
    /// <summary>Проверяет разбор флагов <see cref="IdentityMigratorCommand"/> и классификацию autocommit-миграций 001–012.</summary>
    [Fact]
    public void MigratorParsesFlagsAndIdentifiesConcurrentMigrations()
    {
        Assert.Throws<ArgumentException>(() => IdentityMigratorCommand.Parse([]));
        Assert.Throws<ArgumentException>(() => IdentityMigratorCommand.Parse(["--unknown"]));
        Assert.True(IdentityMigratorCommand.Parse(["--migrate"]).RunPostgresMigrations);

        var migrationsDir = IdentityArchitectureTests.FindBackendRelativePath(
            "services", "Identity", "src", "Infrastructure", "ProductsFlow.Identity.Infrastructure", "Migrations");
        Assert.NotNull(migrationsDir);

        var files = Directory.GetFiles(migrationsDir!, "*.sql").Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(12, files.Length);

        var concurrentNames = files
            .Where(file => IdentityMigrationRunner.RequiresAutocommit(File.ReadAllText(file)))
            .Select(file => Path.GetFileName(file)!)
            .ToArray();
        Assert.Equal(
        [
            "003_identity_outbox_due_index.sql",
            "004_identity_pending_deactivation_index.sql",
            "007_identity_keycloak_due_index.sql",
            "009_identity_keycloak_reactivation_due_index.sql",
            "011_identity_keycloak_reconciliation_due_index.sql",
            "012_identity_keycloak_reconciliation_pending_user_index.sql"
        ], concurrentNames);
    }

    /// <summary>Проверяет fallback строки подключения PostgreSQL и fail-fast валидацию параметров воркеров.</summary>
    [Fact]
    public void HostOptionsEnforceFallbackAndFailFastValidation()
    {
        var fallbackConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Identity"] = "Host=pg.local;Database=identity;Username=identity"
            })
            .Build();

        using var pgProvider = new ServiceCollection()
            .AddIdentityPostgresPersistence(fallbackConfig)
            .BuildServiceProvider();
        var pgOptions = pgProvider.GetRequiredService<IOptionsMonitor<IdentityPostgresOptions>>().CurrentValue;
        Assert.Contains("Host=pg.local", pgOptions.BuildEffectiveConnectionString(), StringComparison.OrdinalIgnoreCase);

        var invalidOutboxConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Identity"] = "Host=pg.local;Database=identity;Username=identity",
                ["RabbitMq:Address"] = "http://invalid-scheme:5672/",
                ["RabbitMq:Username"] = "guest",
                ["RabbitMq:Password"] = "guest",
                ["RabbitMq:DeactivationProofKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            })
            .Build();

        using var badOutboxProvider = new ServiceCollection()
            .AddIdentityOutboxWorker(invalidOutboxConfig)
            .BuildServiceProvider();
        Assert.Throws<OptionsValidationException>(() =>
            badOutboxProvider.GetRequiredService<IOptions<IdentityOutboxWorkerOptions>>().Value);

        var invalidKeycloakWorkerConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Identity"] = "Host=pg.local;Database=identity;Username=identity",
                ["IdentityKeycloakWorker:IdlePollIntervalMilliseconds"] = "10"
            })
            .Build();

        using var badKcProvider = new ServiceCollection()
            .AddIdentityKeycloakWorker(invalidKeycloakWorkerConfig)
            .BuildServiceProvider();
        Assert.Throws<OptionsValidationException>(() =>
            badKcProvider.GetRequiredService<IOptions<KeycloakLifecycleWorkerOptions>>().Value);
    }

    /// <summary>Проверяет пул PostgreSQL и fail-closed поведение клиента Keycloak Admin REST при небезопасном authority.</summary>
    [Fact]
    public async Task PostgresOptionsAndKeycloakFailClosedWorkAsExpected()
    {
        var pgOptions = new IdentityPostgresOptions
        {
            ConnectionString = "Host=localhost;Database=identity;Username=postgres",
            CommandTimeoutSeconds = 15,
            MaxPoolSize = 40,
            MinPoolSize = 5
        };
        var effective = pgOptions.BuildEffectiveConnectionString();
        Assert.Contains("Command Timeout=15", effective, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Maximum Pool Size=40", effective, StringComparison.OrdinalIgnoreCase);

        Assert.True(Keycloak.Inject.IsRealmAuthority("https://sso.example.test/realms/productsflow"));
        Assert.False(Keycloak.Inject.IsRealmAuthority("http://sso.example.test/realms/productsflow"));
        Assert.False(Keycloak.Inject.IsRealmAuthority("https://sso.example.test/realms/productsflow?x=1"));

        using var provider = new ServiceCollection()
            .AddIdentityKeycloakAdminClient(options =>
            {
                options.Authority = "http://insecure.example.test/realms/productsflow";
                options.RevocationClientSecret = "secret";
            })
            .BuildServiceProvider();

        var revoker = provider.GetRequiredService<IKeycloakAccountRevoker>();
        var activator = provider.GetRequiredService<IKeycloakAccountActivator>();
        var inspector = provider.GetRequiredService<IKeycloakAccountInspector>();

        Assert.Equal(KeycloakRevocationFailure.AccessDenied,
            await revoker.RevokeAsync("http://insecure.example.test/realms/productsflow", Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None));
        Assert.Equal(KeycloakRevocationFailure.AccessDenied,
            await activator.EnableAsync("http://insecure.example.test/realms/productsflow", Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None));
        var (_, failure) = await inspector.InspectAsync(
            "http://insecure.example.test/realms/productsflow", Guid.NewGuid(), Guid.NewGuid(), CancellationToken.None);
        Assert.Equal(KeycloakRevocationFailure.AccessDenied, failure);
    }

    /// <summary>Проверяет, что <c>Identity.Host.Api</c> публикует CQRS и lifecycle-метрики на <c>GET /metrics</c> (Prometheus).</summary>
    [Fact]
    public async Task IdentityApiPrometheusMetricsExposesCqrsAndLifecycleCountersAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Observability:PrometheusEnabled"] = "true",
            ["Observability:OtlpEndpoint"] = string.Empty
        });

        var stub = new MetricsStubStores();
        builder.Services.AddIdentityApplication();
        builder.Services.AddSingleton<IIdentityDeactivationStore>(stub);
        builder.Services.AddSingleton<IIdentityReactivationStore>(stub);
        builder.Services.AddSingleton<IIdentityKeycloakLinkStore>(stub);
        builder.Services.AddSingleton<IIdentityKeycloakReconciliationStore>(stub);
        builder.Services.AddSingleton<IIdentityProfileReader>(stub);
        builder.Services.AddSingleton(new JwksAccessTokenVerifier(
            new EmptyHttpClientFactory(),
            Microsoft.Extensions.Options.Options.Create(new IdentityTokenOptions
            {
                BaseAddress = new Uri("https://sso.example.test/realms/productsflow/"),
                UseKeycloak = true,
                Issuer = "https://sso.example.test/realms/productsflow",
                Audience = "identity-api"
            }),
            TimeProvider.System));
        builder.Services.AddIdentityApiTransport();
        builder.Services.AddProductsFlowWebObservability(
            builder.Configuration,
            serviceName: "identity-api-step6-test",
            meterNames:
            [
                IdentityLifecycleTelemetry.MeterName,
                IdentityApplicationMetrics.MeterName
            ],
            activitySourceNames: [IdentityLifecycleTelemetry.ActivitySourceName]);

        await using var app = builder.Build();
        app.MapIdentityApi();
        await app.StartAsync();

        try
        {
            var handler = app.Services.GetRequiredService<ICommandHandler<RequestDeactivationCommand, Guid>>();
            var outcome = await handler.Handle(new RequestDeactivationCommand(Guid.NewGuid(), Guid.NewGuid()), CancellationToken.None);
            Assert.True(outcome.IsSuccess);
            IdentityLifecycleTelemetry.RecordDeactivationRequest(idempotent: false);

            var address = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!
                .Addresses.Single();
            using var client = new HttpClient { BaseAddress = new Uri(address) };
            using var metrics = await client.GetAsync("/metrics");
            Assert.Equal(HttpStatusCode.OK, metrics.StatusCode);

            var body = await metrics.Content.ReadAsStringAsync();
            Assert.Contains("identity_cqrs_requests", body, StringComparison.Ordinal);
            Assert.Contains("identity_deactivation_requests", body, StringComparison.Ordinal);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    /// <summary>Проверяет Dockerfile (4 цели, Server GC + DATAS, hex <c>0x4B</c>), K8s/Helm безопасность, Ingress-изоляцию, разделение секретов и Jenkinsfile Identity.</summary>
    [Fact]
    public void OpsArtifactsDefineFourIsolatedHostsSecurityGcAndSecretSeparation()
    {
        var identityDir = IdentityArchitectureTests.FindBackendRelativePath("services", "Identity")!;

        var dockerfile = File.ReadAllText(Path.Combine(identityDir, "Dockerfile"));
        Assert.Contains("mcr.microsoft.com/dotnet/aspnet:10.0", dockerfile, StringComparison.Ordinal);
        Assert.Contains("mcr.microsoft.com/dotnet/runtime:10.0", dockerfile, StringComparison.Ordinal);
        Assert.Contains("AS api", dockerfile, StringComparison.Ordinal);
        Assert.Contains("AS migrator", dockerfile, StringComparison.Ordinal);
        Assert.Contains("AS outbox-worker", dockerfile, StringComparison.Ordinal);
        Assert.Contains("AS keycloak-worker", dockerfile, StringComparison.Ordinal);
        Assert.Contains("DOTNET_gcServer=1", dockerfile, StringComparison.Ordinal);
        Assert.Contains("DOTNET_gcServer=0", dockerfile, StringComparison.Ordinal);
        Assert.Contains("DOTNET_GCDynamicAdaptationMode=1", dockerfile, StringComparison.Ordinal);
        Assert.Contains("DOTNET_GCHeapHardLimitPercent=0x4B", dockerfile, StringComparison.Ordinal);
        Assert.DoesNotContain("DOTNET_GCHeapHardLimitPercent=75", dockerfile, StringComparison.Ordinal);
        Assert.Contains("USER $APP_UID", dockerfile, StringComparison.Ordinal);

        string[] k8sDeployments =
        [
            Path.Combine(identityDir, "k8s", "deployment-api.yaml"),
            Path.Combine(identityDir, "k8s", "deployment-outbox-worker.yaml"),
            Path.Combine(identityDir, "k8s", "deployment-keycloak-worker.yaml")
        ];
        foreach (var path in k8sDeployments)
        {
            var yaml = File.ReadAllText(path);
            Assert.Contains("runAsNonRoot: true", yaml, StringComparison.Ordinal);
            Assert.Contains("readOnlyRootFilesystem: true", yaml, StringComparison.Ordinal);
            Assert.Contains("allowPrivilegeEscalation: false", yaml, StringComparison.Ordinal);
            Assert.Contains("DOTNET_GCDynamicAdaptationMode", yaml, StringComparison.Ordinal);
            Assert.Contains("\"0x4B\"", yaml, StringComparison.Ordinal);
            Assert.Contains("terminationGracePeriodSeconds: 30", yaml, StringComparison.Ordinal);
            Assert.Contains("[\"sleep\", \"5\"]", yaml, StringComparison.Ordinal);
        }

        var k8sMigrator = File.ReadAllText(Path.Combine(identityDir, "k8s", "job-migrator.yaml"));
        Assert.Contains("--migrate", k8sMigrator, StringComparison.Ordinal);
        Assert.Contains("DOTNET_gcServer", k8sMigrator, StringComparison.Ordinal);
        Assert.Contains("value: \"0\"", k8sMigrator, StringComparison.Ordinal);

        var ingressActive = string.Join('\n', File.ReadAllLines(Path.Combine(identityDir, "k8s", "ingress.yaml"))
            .Where(line => !line.TrimStart().StartsWith('#')));
        Assert.DoesNotContain("/metrics", ingressActive, StringComparison.Ordinal);
        Assert.DoesNotContain("/health", ingressActive, StringComparison.Ordinal);

        var networkPolicy = File.ReadAllText(Path.Combine(identityDir, "k8s", "networkpolicy.yaml"));
        Assert.Contains("identity-api", networkPolicy, StringComparison.Ordinal);
        Assert.Contains("identity-migrator", networkPolicy, StringComparison.Ordinal);
        Assert.Contains("identity-outbox-worker", networkPolicy, StringComparison.Ordinal);
        Assert.Contains("identity-keycloak-worker", networkPolicy, StringComparison.Ordinal);
        Assert.DoesNotContain("identity-worker", networkPolicy, StringComparison.Ordinal);

        var outboxTemplate = File.ReadAllText(Path.Combine(identityDir, "helm", "identity", "templates", "deployment-outbox-worker.yaml"));
        Assert.Contains("RabbitMq__DeactivationProofKey", outboxTemplate, StringComparison.Ordinal);
        Assert.DoesNotContain("Keycloak__RevocationClientSecret", outboxTemplate, StringComparison.Ordinal);

        var keycloakTemplate = File.ReadAllText(Path.Combine(identityDir, "helm", "identity", "templates", "deployment-keycloak-worker.yaml"));
        Assert.Contains("Keycloak__RevocationClientSecret", keycloakTemplate, StringComparison.Ordinal);
        Assert.DoesNotContain("RabbitMq__Password", keycloakTemplate, StringComparison.Ordinal);
        Assert.DoesNotContain("RabbitMq__DeactivationProofKey", keycloakTemplate, StringComparison.Ordinal);

        var migratorTemplate = File.ReadAllText(Path.Combine(identityDir, "helm", "identity", "templates", "job-migrator.yaml"));
        Assert.Contains("argocd.argoproj.io/hook: PreSync", migratorTemplate, StringComparison.Ordinal);
        Assert.Contains("DOTNET_gcServer", migratorTemplate, StringComparison.Ordinal);

        var helmHelpers = File.ReadAllText(Path.Combine(identityDir, "helm", "identity", "templates", "_helpers.tpl"));
        Assert.Contains("identity.gcHeapHardLimitPercentHex", helmHelpers, StringComparison.Ordinal);
        Assert.Contains("0x%X", helmHelpers, StringComparison.Ordinal);

        var jenkinsfile = File.ReadAllText(Path.Combine(identityDir, "ci", "Jenkinsfile"));
        Assert.Contains("identity-migrator", jenkinsfile, StringComparison.Ordinal);
        Assert.Contains("identity-outbox-worker", jenkinsfile, StringComparison.Ordinal);
        Assert.Contains("identity-keycloak-worker", jenkinsfile, StringComparison.Ordinal);
    }

    private sealed class EmptyHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private sealed class MetricsStubStores :
        IIdentityDeactivationStore,
        IIdentityReactivationStore,
        IIdentityKeycloakLinkStore,
        IIdentityKeycloakReconciliationStore,
        IIdentityProfileReader
    {
        public Task<Result<Guid, DomainError>> RequestDeactivationAsync(Guid userId, Guid actorId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<Guid, DomainError>(Guid.NewGuid()));

        public Task<Result<DeactivationOperationView, DomainError>> GetDeactivationOperationAsync(
            Guid actorId, Guid userId, Guid operationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Failure<DeactivationOperationView, DomainError>(DomainError.NotFound("not_found", "Not found")));

        public Task<Result<Guid, DomainError>> RequestReactivationAsync(Guid userId, Guid actorId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<Guid, DomainError>(Guid.NewGuid()));

        public Task<Result<ReactivationOperationView, DomainError>> GetReactivationOperationAsync(
            Guid actorId, Guid userId, Guid operationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Failure<ReactivationOperationView, DomainError>(DomainError.NotFound("not_found", "Not found")));

        public Task<Result<ProvisionKeycloakLinkView, DomainError>> ProvisionLinkAsync(
            Guid userId, string issuer, Guid subject, Guid actorId, string trustedAuthority, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Failure<ProvisionKeycloakLinkView, DomainError>(DomainError.NotFound("not_found", "Not found")));

        public Task<Result<KeycloakLinkView, DomainError>> GetLinkAsync(Guid actorId, Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Failure<KeycloakLinkView, DomainError>(DomainError.NotFound("not_found", "Not found")));

        public Task<Result<Guid, DomainError>> RequestReconciliationAsync(Guid userId, Guid actorId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<Guid, DomainError>(Guid.NewGuid()));

        public Task<Result<HistoricalReconciliationBatchView, DomainError>> EnqueueHistoricalDeactivationsAsync(
            Guid actorId, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<HistoricalReconciliationBatchView, DomainError>(new HistoricalReconciliationBatchView(0, [])));

        public Task<Result<KeycloakReconciliationView, DomainError>> GetReconciliationAsync(
            Guid actorId, Guid userId, Guid reconciliationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Failure<KeycloakReconciliationView, DomainError>(DomainError.NotFound("not_found", "Not found")));

        public Task<Result<UserProfileView, DomainError>> GetProfileAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<UserProfileView, DomainError>(new UserProfileView(userId, "user", true)));
    }
}
