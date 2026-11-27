using System.Net;
using CSharpFunctionalExtensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ProductsFlow.Inventory.Application;
using ProductsFlow.Inventory.Application.Abstractions;
using ProductsFlow.Inventory.Application.Decorators;
using ProductsFlow.Inventory.Domain.Aggregates;
using ProductsFlow.Inventory.Domain.Repositories;
using ProductsFlow.Inventory.Domain.UnitOfWork;
using ProductsFlow.Inventory.Host.Api;
using ProductsFlow.Inventory.Host.Api.Authentication;
using ProductsFlow.Inventory.Messaging.Kafka;
using ProductsFlow.Inventory.ReadModel.MongoDb;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Observability;
using InventoryAggregate = ProductsFlow.Inventory.Domain.Aggregates.Inventory;

namespace ProductsFlow.Inventory.Infrastructure.Tests;

/// <summary>
/// Тесты Шага 6 (Observability / Prometheus, Server GC + DATAS <c>0x4B</c>, 5 Docker targets, Kubernetes / Helm)
/// для микросервиса <c>Inventory</c>.
/// </summary>
public sealed class InventoryStep6OpsAndObservabilityTests
{
    /// <summary>
    /// Проверяет, что <c>Inventory.Host.Api</c> публикует на <c>GET /metrics</c> счётчики
    /// CQRS (<c>inventory_cqrs_requests</c>), Kafka (<c>inventory_kafka_produced</c>) и MongoDB (<c>inventory_mongo_operations</c>).
    /// </summary>
    /// <returns>Задача проверки Prometheus scrape.</returns>
    [Fact]
    public async Task InventoryApiPrometheusMetricsExposesCqrsKafkaAndMongoCountersAsync()
    {
        var productId = Guid.NewGuid();
        var harness = new MinimalHarness(productId);

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseKestrelCore();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Observability:PrometheusEnabled"] = "true",
            ["Observability:OtlpEndpoint"] = string.Empty
        });

        builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
        builder.Services.AddSingleton<IInventoryActorResolver>(harness);
        builder.Services.AddSingleton<IInventoryUnitOfWorkFactory>(harness);
        builder.Services.AddSingleton<IInventoryReadModelReader>(harness);
        builder.Services.AddSingleton<InventoryKafkaMetrics>();
        builder.Services.AddSingleton<InventoryMongoMetrics>();

        builder.Services.AddInventoryUseCases();
        builder.Services.AddInventoryReadQueries();
        builder.Services.AddInventoryApiTransport();
        builder.Services.AddProductsFlowWebObservability(
            builder.Configuration,
            serviceName: "inventory-api-step6-test",
            activitySourceNames: [InventoryKafkaDiagnostics.SourceName],
            meterNames:
            [
                InventoryApplicationMetrics.MeterName,
                InventoryKafkaDiagnostics.SourceName,
                InventoryMongoMetrics.MeterName
            ]);

        var app = builder.Build();
        app.MapInventoryApi();
        await app.StartAsync();

        try
        {
            var address = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!
                .Addresses.Single();

            using var client = new HttpClient { BaseAddress = new Uri(address) };
            using var stock = await client.GetAsync($"/api/v1/inventory/{productId}");
            Assert.Equal(HttpStatusCode.OK, stock.StatusCode);

            app.Services.GetRequiredService<InventoryKafkaMetrics>()
                .RecordProduced(InventoryKafkaTopics.InventoryEvents, "inventory.adjusted.v1", "success", 2.5);
            app.Services.GetRequiredService<InventoryMongoMetrics>()
                .RecordOperation("stock", "upsert", "success");

            using var metrics = await client.GetAsync("/metrics");
            Assert.Equal(HttpStatusCode.OK, metrics.StatusCode);

            var text = await metrics.Content.ReadAsStringAsync();
            Assert.Contains("inventory_cqrs_requests", text, StringComparison.Ordinal);
            Assert.Contains("inventory_kafka_produced", text, StringComparison.Ordinal);
            Assert.Contains("inventory_mongo_operations", text, StringComparison.Ordinal);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    /// <summary>
    /// Проверяет <c>Dockerfile</c> Inventory: 5 таргетов, <c>ProductsFlow.Messaging.Kafka</c>,
    /// Server GC + DATAS, hex <c>0x4B</c> (без ошибочного <c>=75</c>), <c>USER $APP_UID</c>.
    /// </summary>
    [Fact]
    public void InventoryDockerfileEnforcesServerGcDatasHexLimitFiveTargetsAndNonRootRuntime()
    {
        var dir = LocateInventoryServiceDirectory();
        var dockerfile = File.ReadAllText(Path.Combine(dir, "Dockerfile"));

        Assert.Contains("mcr.microsoft.com/dotnet/aspnet:10.0", dockerfile, StringComparison.Ordinal);
        Assert.Contains("mcr.microsoft.com/dotnet/runtime:10.0", dockerfile, StringComparison.Ordinal);
        Assert.Contains("libs/ProductsFlow.Messaging.Kafka/ProductsFlow.Messaging.Kafka.csproj", dockerfile, StringComparison.Ordinal);
        Assert.Contains("AS api", dockerfile, StringComparison.Ordinal);
        Assert.Contains("AS migrator", dockerfile, StringComparison.Ordinal);
        Assert.Contains("AS saga-worker", dockerfile, StringComparison.Ordinal);
        Assert.Contains("AS outbox-worker", dockerfile, StringComparison.Ordinal);
        Assert.Contains("AS readmodel-worker", dockerfile, StringComparison.Ordinal);

        Assert.Contains("DOTNET_gcServer=1", dockerfile, StringComparison.Ordinal);
        Assert.Contains("DOTNET_gcServer=0", dockerfile, StringComparison.Ordinal);
        Assert.Contains("DOTNET_GCDynamicAdaptationMode=1", dockerfile, StringComparison.Ordinal);
        Assert.Contains("DOTNET_GCHeapHardLimitPercent=0x4B", dockerfile, StringComparison.Ordinal);
        Assert.DoesNotContain("DOTNET_GCHeapHardLimitPercent=75", dockerfile, StringComparison.Ordinal);
        Assert.Contains("USER $APP_UID", dockerfile, StringComparison.Ordinal);
    }

    /// <summary>
    /// Проверяет K8s и Helm-манифесты Inventory: безопасность контейнеров, <c>0x4B</c>, <c>preStop: sleep 5</c>,
    /// изоляция <c>/metrics</c> от <c>Ingress</c> и PreSync мигратор с <c>--bootstrap-readmodel</c>.
    /// </summary>
    [Fact]
    public void InventoryK8sAndHelmManifestsEnforceSecurityGcIngressIsolationAndPreSync()
    {
        var dir = LocateInventoryServiceDirectory();

        string[] deployments =
        [
            Path.Combine(dir, "k8s", "deployment-api.yaml"),
            Path.Combine(dir, "k8s", "deployment-saga-worker.yaml"),
            Path.Combine(dir, "k8s", "deployment-outbox-worker.yaml"),
            Path.Combine(dir, "k8s", "deployment-readmodel-worker.yaml")
        ];

        foreach (var path in deployments)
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

        var ingressActiveLines = string.Join(
            '\n',
            File.ReadAllLines(Path.Combine(dir, "k8s", "service-and-ingress.yaml"))
                .Where(line => !line.TrimStart().StartsWith('#')));
        Assert.DoesNotContain("/metrics", ingressActiveLines, StringComparison.Ordinal);
        Assert.DoesNotContain("/health", ingressActiveLines, StringComparison.Ordinal);

        var k8sMigrator = File.ReadAllText(Path.Combine(dir, "k8s", "job-migrator.yaml"));
        Assert.Contains("--bootstrap-readmodel", k8sMigrator, StringComparison.Ordinal);

        var helmHelpers = File.ReadAllText(Path.Combine(dir, "helm", "inventory", "templates", "_helpers.tpl"));
        Assert.Contains("inventory.gcHeapHardLimitPercentHex", helmHelpers, StringComparison.Ordinal);
        Assert.Contains("0x%X", helmHelpers, StringComparison.Ordinal);

        var helmMigrator = File.ReadAllText(Path.Combine(dir, "helm", "inventory", "templates", "job-migrator.yaml"));
        Assert.Contains("argocd.argoproj.io/hook: PreSync", helmMigrator, StringComparison.Ordinal);

        string[] expectedHelmTemplates =
        [
            "_helpers.tpl",
            "deployment-api.yaml",
            "deployment-outbox-worker.yaml",
            "deployment-readmodel-worker.yaml",
            "deployment-saga-worker.yaml",
            "service-api.yaml",
            "ingress.yaml",
            "hpa.yaml",
            "pdb.yaml",
            "networkpolicy.yaml",
            "job-migrator.yaml"
        ];

        foreach (var template in expectedHelmTemplates)
        {
            var templatePath = Path.Combine(dir, "helm", "inventory", "templates", template);
            Assert.True(File.Exists(templatePath), $"Missing Inventory Helm template: {template}");
        }

        var helmValues = File.ReadAllText(Path.Combine(dir, "helm", "inventory", "values.yaml"));
        Assert.Contains("runAsNonRoot: true", helmValues, StringComparison.Ordinal);
        Assert.Contains("readOnlyRootFilesystem: true", helmValues, StringComparison.Ordinal);
        Assert.Contains("allowPrivilegeEscalation: false", helmValues, StringComparison.Ordinal);
        Assert.Contains("/api/v1/inventory", helmValues, StringComparison.Ordinal);
        Assert.DoesNotContain("/metrics", File.ReadAllText(Path.Combine(dir, "helm", "inventory", "templates", "ingress.yaml")), StringComparison.Ordinal);
    }

    private static string LocateInventoryServiceDirectory()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "backend", "services", "Inventory");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Unable to locate backend/services/Inventory.");
    }

    private sealed class MinimalHarness(Guid productId)
        : IInventoryActorResolver, IInventoryUnitOfWorkFactory, IInventoryReadModelReader
    {
        public Task<Result<Actor, DomainError>> ResolveAsync(string token, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Failure<Actor, DomainError>(DomainError.Unauthorized("invalid", "Invalid")));

        public Task<IInventoryUnitOfWork> BeginAsync(CancellationToken cancellationToken = default, string? actorId = null, string? traceContext = null) =>
            Task.FromResult<IInventoryUnitOfWork>(new EmptyUnit());

        public Task<InventoryStockReadView?> GetStockByProductIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult<InventoryStockReadView?>(id == productId
                ? new InventoryStockReadView(productId, 10, 2, 8, 1, DateTimeOffset.UtcNow)
                : null);

        public Task<InventoryReservationReadView?> GetReservationByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default) =>
            Task.FromResult<InventoryReservationReadView?>(null);

        private sealed class EmptyUnit : IInventoryUnitOfWork
        {
            public IInventoryRepository Inventory { get; } = new EmptyStockRepo();
            public IReservationRepository Reservations { get; } = new EmptyResRepo();
            public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public Task RollbackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private sealed class EmptyStockRepo : IInventoryRepository
        {
            public Task<InventoryAggregate?> GetByProductIdAsync(Guid productId, CancellationToken cancellationToken = default) => Task.FromResult<InventoryAggregate?>(null);
            public Task<bool> CreateZeroAsync(Guid productId, CancellationToken cancellationToken = default) => Task.FromResult(false);
            public Task<Result<InventoryAggregate, DomainError>?> AdjustAsync(Guid productId, int delta, string reason, CancellationToken cancellationToken = default) => Task.FromResult<Result<InventoryAggregate, DomainError>?>(null);
            public Task<Result<InventoryAggregate, DomainError>?> ReserveAsync(Guid productId, int quantity, CancellationToken cancellationToken = default) => Task.FromResult<Result<InventoryAggregate, DomainError>?>(null);
            public Task<Result<InventoryAggregate, DomainError>?> ReleaseAsync(Guid productId, int quantity, CancellationToken cancellationToken = default) => Task.FromResult<Result<InventoryAggregate, DomainError>?>(null);
        }

        private sealed class EmptyResRepo : IReservationRepository
        {
            public Task<Reservation?> GetByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default) => Task.FromResult<Reservation?>(null);
            public Task<bool> TryCreateAsync(Reservation reservation, CancellationToken cancellationToken = default) => Task.FromResult(false);
            public Task<IReadOnlyList<Reservation>> ClaimExpiredAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Reservation>>(Array.Empty<Reservation>());
            public Task SaveAsync(Reservation reservation, CancellationToken cancellationToken = default) => Task.CompletedTask;
        }
    }
}
