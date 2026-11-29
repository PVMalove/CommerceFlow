using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Order.CatalogClient;
using ProductsFlow.Order.Host.OutboxWorker;
using ProductsFlow.Order.Persistence.Postgres;

namespace ProductsFlow.Order.Infrastructure.Tests;

/// <summary>
/// Модульные проверки Phase 2 для интеграции Order со Storefront API:
/// <list type="bullet">
/// <item><description><see cref="KeycloakOrderCatalogTokenProvider"/> (Token Exchange V2 <c>order-api → checkout-quote</c>, Single-Flight кэш, проброс при <c>Enabled=false</c>);</description></item>
/// <item><description><see cref="PostgresOrderIdempotencyRetentionPruner"/> (lock-free 7d компактизация и 90d удаление, регистрация в <c>Host.OutboxWorker</c>);</description></item>
/// <item><description>экспонирование внутреннего gRPC-порта <c>8081</c> (<c>kubernetes.io/h2c</c>) в Helm-чартах <c>Order</c> и <c>Identity</c>.</description></item>
/// </list>
/// </summary>
public sealed class OrderBffPhase2Tests
{
    /// <summary>Проверяет pass-through при Enabled=false и кэширующий Single-Flight Token Exchange V2 при Enabled=true.</summary>
    [Fact]
    public async Task TokenProviderSupportsPassThroughAndSingleFlightTokenExchangeV2()
    {
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero));
        var handler = new CountingTokenExchangeHandler();
        var factory = new SingleClientFactory(new HttpClient(handler));

        // 1. Pass-through при Enabled = false (ни одного HTTP-запроса в Keycloak).
        var disabledProvider = new KeycloakOrderCatalogTokenProvider(
            factory,
            new StaticOptionsMonitor<OrderCatalogTokenExchangeOptions>(new OrderCatalogTokenExchangeOptions { Enabled = false }),
            clock,
            NullLogger<KeycloakOrderCatalogTokenProvider>.Instance);
        var passThrough = await disabledProvider.ResolveCatalogTokenAsync("incoming.token.1");
        Assert.True(passThrough.IsSuccess);
        Assert.Equal("incoming.token.1", passThrough.Value);
        Assert.Equal(0, handler.Calls);

        // 2. Enabled = true: 8 параллельных запросов с одним subject_token делают ровно 1 обмен и возвращают delegated token.
        var enabledOptions = new OrderCatalogTokenExchangeOptions
        {
            Enabled = true,
            Authority = "https://sso.example.test/realms/productsflow",
            ClientId = "order-api",
            ClientSecret = "order-secret",
            TargetAudience = "catalog-checkout",
            TargetScope = "checkout-quote"
        };
        var enabledProvider = new KeycloakOrderCatalogTokenProvider(
            factory,
            new StaticOptionsMonitor<OrderCatalogTokenExchangeOptions>(enabledOptions),
            clock,
            NullLogger<KeycloakOrderCatalogTokenProvider>.Instance);

        var tasks = Enumerable.Range(0, 8)
            .Select(_ => enabledProvider.ResolveCatalogTokenAsync("subject.token.alpha"))
            .ToArray();
        var results = await Task.WhenAll(tasks);

        Assert.All(results, result =>
        {
            Assert.True(result.IsSuccess);
            Assert.Equal("delegated.catalog.quote.token", result.Value);
        });
        Assert.Equal(1, handler.Calls);
        Assert.Contains("audience=catalog-checkout", handler.LastFormBody, StringComparison.Ordinal);
        Assert.Contains("scope=checkout-quote", handler.LastFormBody, StringComparison.Ordinal);
        Assert.Contains("client_id=order-api", handler.LastFormBody, StringComparison.Ordinal);
    }

    /// <summary>Проверяет SQL-запросы lock-free компактизации и регистрацию pruner в Host.OutboxWorker.</summary>
    [Fact]
    public void IdempotencyRetentionPrunerUsesSkipLockedAndRegistersInOutboxWorker()
    {
        Assert.Contains("FOR UPDATE SKIP LOCKED", PostgresOrderIdempotencyRetentionPruner.CompactSql, StringComparison.Ordinal);
        Assert.Contains("request_fingerprint_v2 = NULL", PostgresOrderIdempotencyRetentionPruner.CompactSql, StringComparison.Ordinal);
        Assert.Contains("compacted_at = @nowUtc", PostgresOrderIdempotencyRetentionPruner.CompactSql, StringComparison.Ordinal);
        Assert.Contains("FOR UPDATE SKIP LOCKED", PostgresOrderIdempotencyRetentionPruner.DeleteSql, StringComparison.Ordinal);
        Assert.Contains("DELETE FROM idempotency_keys", PostgresOrderIdempotencyRetentionPruner.DeleteSql, StringComparison.Ordinal);

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OrderPostgres:ConnectionString"] = "Host=localhost;Port=5432;Database=orders;Username=order_app;Password=secret",
                ["OrderKafka:BootstrapServers"] = "kafka:9092",
                ["OrderOutboxWorker:Enabled"] = "true"
            })
            .Build();

        using var provider = new ServiceCollection()
            .AddLogging()
            .AddOrderOutboxWorker(configuration)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        var targets = provider.GetServices<IOutboxRetentionPruner>()
            .Select(pruner => pruner.TargetName)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("order.outbox_messages", targets);
        Assert.Contains("order.idempotency_keys", targets);
    }

    /// <summary>Проверяет, что Helm-чарты Order и Identity экспонируют внутренний gRPC-порт 8081 (h2c) и ограничивают его NetworkPolicy.</summary>
    [Fact]
    public void OrderAndIdentityHelmChartsExposeInternalGrpcPort8081()
    {
        var backendRoot = FindBackendRoot();

        foreach (var (serviceDir, chartName) in new[] { ("Order", "order"), ("Identity", "identity") })
        {
            var chartRoot = Path.Combine(backendRoot, "services", serviceDir, "helm", chartName);
            var values = File.ReadAllText(Path.Combine(chartRoot, "values.yaml"));
            var serviceYaml = File.ReadAllText(Path.Combine(chartRoot, "templates", "service-api.yaml"));
            var deploymentYaml = File.ReadAllText(Path.Combine(chartRoot, "templates", "deployment-api.yaml"));
            var networkPolicyYaml = File.ReadAllText(Path.Combine(chartRoot, "templates", "networkpolicy.yaml"));

            Assert.Contains("grpc: 8081", values, StringComparison.Ordinal);
            Assert.Contains("grpcPort: 8081", values, StringComparison.Ordinal);
            Assert.Contains("kubernetes.io/h2c", serviceYaml, StringComparison.Ordinal);
            Assert.Contains("name: grpc", deploymentYaml, StringComparison.Ordinal);
            Assert.Contains(".Values.api.ports.grpc", networkPolicyYaml, StringComparison.Ordinal);
        }

        // Проверяем наличие storefront-api в едином Grafana RED/USE + SLO дашборде.
        var dashboard = File.ReadAllText(Path.Combine(
            backendRoot, "observability", "grafana", "productsflow-highload-slo-dashboard.json"));
        Assert.Contains("storefront-api", dashboard, StringComparison.Ordinal);
    }

    private static string FindBackendRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "ProductsFlow.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate backend/ProductsFlow.sln.");
    }

    private sealed class CountingTokenExchangeHandler : HttpMessageHandler
    {
        private int calls;
        public int Calls => Volatile.Read(ref calls);
        public string LastFormBody { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            LastFormBody = request.Content is not null
                ? await request.Content.ReadAsStringAsync(cancellationToken)
                : string.Empty;
            await Task.Delay(25, cancellationToken);

            var payload = JsonSerializer.Serialize(new
            {
                access_token = "delegated.catalog.quote.token",
                expires_in = 120
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class SingleClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
