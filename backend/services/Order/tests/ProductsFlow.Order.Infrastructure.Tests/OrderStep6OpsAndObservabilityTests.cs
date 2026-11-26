using System.Net;
using System.Net.Http.Headers;
using CSharpFunctionalExtensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Observability;
using ProductsFlow.Order.Application;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Application.Checkout;
using ProductsFlow.Order.Application.Decorators;
using ProductsFlow.Order.Contracts.Sagas;
using ProductsFlow.Order.Domain.Aggregates;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Repositories;
using ProductsFlow.Order.Domain.UnitOfWork;
using ProductsFlow.Order.Domain.ValueObjects;
using ProductsFlow.Order.Host.Api;
using ProductsFlow.Order.Messaging.Kafka;
using ProductsFlow.Security.Identity.Abstractions;
using OrderAggregate = ProductsFlow.Order.Domain.Aggregates.Order;

namespace ProductsFlow.Order.Infrastructure.Tests;

/// <summary>
/// Тесты Шага 6 (Observability, Server GC / DATAS, Kubernetes / Helm и гигиена документации)
/// для микросервиса <c>Order</c>.
/// </summary>
public sealed class OrderStep6OpsAndObservabilityTests
{
    /// <summary>
    /// Проверяет, что <c>ProductsFlow.Order.Host.Api</c> с подключённым <c>AddProductsFlowWebObservability</c>
    /// публикует Prometheus-метрики на <c>GET /metrics</c>, включая счётчики и гистограммы CQRS (<c>order_cqrs_*</c>)
    /// и адаптера Apache Kafka (<c>order_kafka_*</c>).
    /// </summary>
    /// <returns>Задача сквозной проверки Prometheus-эндпоинта.</returns>
    [Fact]
    public async Task OrderApiPrometheusMetricsEndpointExposesCqrsAndKafkaCountersAsync()
    {
        var buyerId = Guid.NewGuid();
        var harness = new MinimalApiHarness(buyerId);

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
        builder.Services.AddSingleton<IAccessTokenVerifier>(harness);
        builder.Services.AddSingleton<ICheckoutUnitOfWorkFactory>(harness);
        builder.Services.AddSingleton<ICheckoutTransactionFactory>(harness);
        builder.Services.AddSingleton<ICheckoutQuoteProvider>(harness);

        builder.Services.AddOrderAllUseCases();
        builder.Services.AddOrderApiTransport();
        builder.Services.AddSingleton<OrderKafkaMetrics>();
        builder.Services.AddProductsFlowWebObservability(
            builder.Configuration,
            serviceName: "order-api-test",
            activitySourceNames:
            [
                "ProductsFlow.Order.Sagas",
                OrderKafkaDiagnostics.SourceName
            ],
            meterNames:
            [
                OrderApplicationMetrics.MeterName,
                OrderKafkaDiagnostics.SourceName
            ]);

        var app = builder.Build();
        app.MapOrderApi();
        await app.StartAsync();

        try
        {
            var address = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!
                .Addresses.Single();

            using var client = new HttpClient { BaseAddress = new Uri(address) };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "metrics-token");

            using var cartResponse = await client.GetAsync("/api/v1/cart");
            Assert.Equal(HttpStatusCode.OK, cartResponse.StatusCode);

            var kafkaMetrics = app.Services.GetRequiredService<OrderKafkaMetrics>();
            kafkaMetrics.RecordProduced(OrderKafkaTopics.OrderEvents, "order.completed.v1", "success", 3.2);
            kafkaMetrics.RecordDeadLetter(OrderKafkaTopics.SagaReplies, "invalid_json");

            using var metricsResponse = await client.GetAsync("/metrics");
            Assert.Equal(HttpStatusCode.OK, metricsResponse.StatusCode);

            var metricsText = await metricsResponse.Content.ReadAsStringAsync();
            Assert.Contains("order_cqrs_requests", metricsText, StringComparison.Ordinal);
            Assert.Contains("order_cqrs_duration_ms", metricsText, StringComparison.Ordinal);
            Assert.Contains("order_kafka_produced", metricsText, StringComparison.Ordinal);
            Assert.Contains("order_kafka_dlq_routed", metricsText, StringComparison.Ordinal);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    /// <summary>
    /// Проверяет, что <c>Dockerfile</c> сервиса Order собирает 4 хоста на корректных базовых образах .NET 10,
    /// включает Server GC + DATAS (<c>DOTNET_GCDynamicAdaptationMode=1</c>), задаёт лимит кучи в hex (<c>0x4B</c>)
    /// и запускает контейнеры от не-root пользователя <c>$APP_UID</c>.
    /// </summary>
    [Fact]
    public void OrderDockerfileEnforcesServerGcDatasHexLimitAndNonRootRuntime()
    {
        var orderDir = LocateOrderServiceDirectory();
        var dockerfile = File.ReadAllText(Path.Combine(orderDir, "Dockerfile"));

        Assert.Contains("mcr.microsoft.com/dotnet/aspnet:10.0", dockerfile, StringComparison.Ordinal);
        Assert.Contains("mcr.microsoft.com/dotnet/runtime:10.0", dockerfile, StringComparison.Ordinal);
        Assert.Contains("AS api", dockerfile, StringComparison.Ordinal);
        Assert.Contains("AS migrator", dockerfile, StringComparison.Ordinal);
        Assert.Contains("AS saga-worker", dockerfile, StringComparison.Ordinal);
        Assert.Contains("AS outbox-worker", dockerfile, StringComparison.Ordinal);

        Assert.Contains("DOTNET_gcServer=1", dockerfile, StringComparison.Ordinal);
        Assert.Contains("DOTNET_gcServer=0", dockerfile, StringComparison.Ordinal);
        Assert.Contains("DOTNET_GCDynamicAdaptationMode=1", dockerfile, StringComparison.Ordinal);
        Assert.Contains("DOTNET_GCHeapHardLimitPercent=0x4B", dockerfile, StringComparison.Ordinal);
        Assert.DoesNotContain("DOTNET_GCHeapHardLimitPercent=75", dockerfile, StringComparison.Ordinal);
        Assert.Contains("USER $APP_UID", dockerfile, StringComparison.Ordinal);
    }

    /// <summary>
    /// Проверяет синхронизацию K8s и Helm-манифестов Order: безопасность (<c>runAsNonRoot</c>, <c>readOnlyRootFilesystem</c>),
    /// hex-конвертацию <c>0x4B</c>, изоляцию <c>/metrics</c> от <c>Ingress</c>, PreSync Job миграций
    /// и наличие переменных PostgreSQL + Kafka в <c>order-saga-worker</c> (добавленных на Шаге 5).
    /// </summary>
    [Fact]
    public void OrderK8sAndHelmManifestsEnforceSecurityGcAndStep5SagaWorkerEnv()
    {
        var orderDir = LocateOrderServiceDirectory();

        string[] k8sDeployments =
        [
            Path.Combine(orderDir, "k8s", "deployment-api.yaml"),
            Path.Combine(orderDir, "k8s", "deployment-outbox-worker.yaml"),
            Path.Combine(orderDir, "k8s", "deployment-saga-worker.yaml")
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

        var k8sIngressActiveLines = string.Join(
            '\n',
            File.ReadAllLines(Path.Combine(orderDir, "k8s", "ingress.yaml"))
                .Where(line => !line.TrimStart().StartsWith('#')));
        Assert.DoesNotContain("/metrics", k8sIngressActiveLines, StringComparison.Ordinal);
        Assert.DoesNotContain("/health", k8sIngressActiveLines, StringComparison.Ordinal);

        string[] sagaWorkerManifests =
        [
            Path.Combine(orderDir, "k8s", "deployment-saga-worker.yaml"),
            Path.Combine(orderDir, "helm", "order", "templates", "deployment-saga-worker.yaml")
        ];

        foreach (var path in sagaWorkerManifests)
        {
            var yaml = File.ReadAllText(path);
            Assert.Contains("OrderPostgres__ConnectionString", yaml, StringComparison.Ordinal);
            Assert.Contains("OrderKafka__BootstrapServers", yaml, StringComparison.Ordinal);
            Assert.Contains("OrderKafka__ClientId", yaml, StringComparison.Ordinal);
            Assert.Contains("OrderSagaWorker__EnableKafkaReplyConsumer", yaml, StringComparison.Ordinal);
        }

        var helmHelpers = File.ReadAllText(Path.Combine(orderDir, "helm", "order", "templates", "_helpers.tpl"));
        Assert.Contains("order.gcHeapHardLimitPercentHex", helmHelpers, StringComparison.Ordinal);
        Assert.Contains("0x%X", helmHelpers, StringComparison.Ordinal);

        var helmMigrator = File.ReadAllText(Path.Combine(orderDir, "helm", "order", "templates", "job-migrator.yaml"));
        Assert.Contains("argocd.argoproj.io/hook: PreSync", helmMigrator, StringComparison.Ordinal);
    }

    private static string LocateOrderServiceDirectory()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "backend", "services", "Order");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            candidate = Path.Combine(current.FullName, "services", "Order");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Unable to locate backend/services/Order from test output directory.");
    }

    private sealed class MinimalApiHarness(Guid userId)
        : IAccessTokenVerifier, ICheckoutUnitOfWorkFactory, ICheckoutTransactionFactory, ICheckoutQuoteProvider
    {
        public Task<Result<Guid, DomainError>>
            VerifyAsync(string token, CancellationToken cancellationToken = default) =>
            Task.FromResult(token == "metrics-token"
                ? Result.Success<Guid, DomainError>(userId)
                : Result.Failure<Guid, DomainError>(DomainError.Unauthorized("invalid_token", "Invalid token.")));

        public Task<ICheckoutUnitOfWork> BeginAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<ICheckoutUnitOfWork>(new Unit());

        Task<ICheckoutTransaction> ICheckoutTransactionFactory.BeginAsync(CancellationToken cancellationToken) =>
            Task.FromResult<ICheckoutTransaction>(new Unit());

        public Task<Result<long, DomainError>> GetUnitPriceKopecksAsync(
            Guid productId, int quantity, string bearerToken, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<long, DomainError>(1000L));

        private sealed class Unit : ICheckoutUnitOfWork, ICheckoutTransaction
        {
            public ICartRepository Carts
            {
                get;
            } = new EmptyCartRepository();

            public IOrderRepository Orders
            {
                get;
            } = new EmptyOrderRepository();

            public IIdempotencyKeyRepository IdempotencyKeys
            {
                get;
            } = new EmptyKeyRepository();

            public ISagaCommandOutboxRepository SagaCommandOutbox
            {
                get;
            } = new EmptyOutbox();

            public Task EnqueueSagaAsync(StartOrderSaga message, CancellationToken cancellationToken = default) =>
                Task.CompletedTask;

            public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public Task RollbackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private sealed class EmptyCartRepository : ICartRepository
        {
            public Task<Cart> GetOrCreateForUserAsync(Guid userId, CancellationToken cancellationToken = default) =>
                Task.FromResult(Cart.Create(CartId.NewId(), CustomerId.Create(userId).Value, DateTimeOffset.UtcNow)
                    .Value);

            public Task<Cart?> GetForUserAsync(Guid userId, CancellationToken cancellationToken = default) =>
                Task.FromResult<Cart?>(null);

            public Task<Cart?> GetLockedForUserAsync(Guid userId, CancellationToken cancellationToken = default) =>
                Task.FromResult<Cart?>(null);

            public Task<Cart?> GetLineOwnerAsync(Guid lineId, CancellationToken cancellationToken = default) =>
                Task.FromResult<Cart?>(null);

            public Task<Cart?> GetLockedByOrderAsync(Guid orderId, CancellationToken cancellationToken = default) =>
                Task.FromResult<Cart?>(null);

            public Task SaveAsync(Cart cart, CancellationToken cancellationToken = default) => Task.CompletedTask;
        }

        private sealed class EmptyOrderRepository : IOrderRepository
        {
            public Task<OrderAggregate?> GetByIdAsync(Guid orderId, CancellationToken cancellationToken = default) =>
                Task.FromResult<OrderAggregate?>(null);

            public Task<OrderAggregate?>
                GetLockedByIdAsync(Guid orderId, CancellationToken cancellationToken = default) =>
                Task.FromResult<OrderAggregate?>(null);

            public Task SaveAsync(OrderAggregate order, CancellationToken cancellationToken = default) =>
                Task.CompletedTask;
        }

        private sealed class EmptyKeyRepository : IIdempotencyKeyRepository
        {
            public Task<IdempotencyKeyRecord?> GetAsync(Guid userId, string key,
                CancellationToken cancellationToken = default) =>
                Task.FromResult<IdempotencyKeyRecord?>(null);

            public Task SaveAsync(IdempotencyKeyRecord record, CancellationToken cancellationToken = default) =>
                Task.CompletedTask;
        }

        private sealed class EmptyOutbox : ISagaCommandOutboxRepository
        {
            public Task EnqueueAsync(Guid orderId, IReadOnlyList<OrderLine> lines,
                CancellationToken cancellationToken = default) => Task.CompletedTask;

            public Task EnqueueAuthorizationAsync(Guid orderId, long amountKopecks, string paymentMethodToken,
                CancellationToken cancellationToken = default) => Task.CompletedTask;

            public Task EnqueueReleaseAsync(Guid orderId, CancellationToken cancellationToken = default) =>
                Task.CompletedTask;

            public Task EnqueueAllocationAsync(Guid orderId, CancellationToken cancellationToken = default) =>
                Task.CompletedTask;

            public Task EnqueueCaptureAsync(Guid orderId, Guid authorizationId,
                CancellationToken cancellationToken = default) => Task.CompletedTask;

            public Task EnqueueVoidAsync(Guid orderId, Guid authorizationId,
                CancellationToken cancellationToken = default) => Task.CompletedTask;
        }
    }
}
