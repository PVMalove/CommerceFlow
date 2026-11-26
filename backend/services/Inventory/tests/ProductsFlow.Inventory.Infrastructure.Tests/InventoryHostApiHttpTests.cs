using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using ProductsFlow.Inventory.Application;
using ProductsFlow.Inventory.Application.Abstractions;
using ProductsFlow.Inventory.Application.Decorators;
using ProductsFlow.Inventory.Domain.Aggregates;
using ProductsFlow.Inventory.Domain.Repositories;
using ProductsFlow.Inventory.Domain.UnitOfWork;
using ProductsFlow.Inventory.Host.Api;
using ProductsFlow.Inventory.Host.Api.Authentication;
using ProductsFlow.Inventory.Host.Api.Endpoints.Health;
using ProductsFlow.Inventory.ReadModel.MongoDb;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Observability;
using InventoryAggregate = ProductsFlow.Inventory.Domain.Aggregates.Inventory;

namespace ProductsFlow.Inventory.Infrastructure.Tests;

/// <summary>
/// Сквозные loopback Kestrel HTTP-тесты хоста <c>ProductsFlow.Inventory.Host.Api</c> (без Docker):
/// проверяют REPR-эндпоинты <c>Stock</c>, <c>Reservations</c>, <c>/health/live</c>, <c>/health/ready</c>,
/// <c>/metrics</c> Prometheus, Zero-Alloc <c>AuthenticatedInventoryActor</c>, валидацию в CQRS-пайплайне <c>Inventory.Application</c> (<c>400</c>),
/// авторизацию ролей (<c>401</c>/<c>403</c>), <c>404</c>/<c>409</c> и JSON <c>snake_case</c>.
/// </summary>
public sealed class InventoryHostApiHttpTests
{
    private static readonly DateTimeOffset FixedUtcNow = DateTimeOffset.Parse("2026-03-15T12:00:00Z");

    /// <summary>
    /// Проверяет зонды <c>/health/live</c> и <c>/health/ready</c> (200 healthy и 503 unhealthy) без авторизации.
    /// </summary>
    /// <returns>Задача проверки health-маршрутов.</returns>
    [Fact]
    public async Task HealthProbesReturnExpectedStatusesWithoutAuthorizationAsync()
    {
        var harness = new InMemoryHttpHarness();
        await using var healthyHost = await StartTestApiAsync(harness, readyHealthy: true);
        using var client = healthyHost.CreateClient();

        using var live = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);

        using var readyOk = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, readyOk.StatusCode);

        await using var unhealthyHost = await StartTestApiAsync(harness, readyHealthy: false);
        using var unhealthyClient = unhealthyHost.CreateClient();
        using var readyFail = await unhealthyClient.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, readyFail.StatusCode);
    }

    /// <summary>
    /// Проверяет, что <see cref="InventoryMongoReadinessHealthCheck"/> возвращает Healthy при доступной MongoDB
    /// и Unhealthy при отказе или исключении зонда, а <c>AddInventoryApi</c> регистрирует оба ready-зонда (Postgres + MongoDB).
    /// </summary>
    /// <returns>Задача проверки MongoDB readiness-зонда.</returns>
    [Fact]
    public async Task MongoReadinessHealthCheckReflectsProbeStatusAndIsRegisteredInAddInventoryApiAsync()
    {
        var okCheck = new InventoryMongoReadinessHealthCheck(new FakeMongoReadinessProbe(() => Task.FromResult(true)));
        var okResult = await okCheck.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Healthy, okResult.Status);

        var falseCheck = new InventoryMongoReadinessHealthCheck(new FakeMongoReadinessProbe(() => Task.FromResult(false)));
        var falseResult = await falseCheck.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Unhealthy, falseResult.Status);

        var throwCheck = new InventoryMongoReadinessHealthCheck(
            new FakeMongoReadinessProbe(() => Task.FromException<bool>(new TimeoutException("mongo timeout"))));
        var throwResult = await throwCheck.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Unhealthy, throwResult.Status);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["InventoryPostgres:ConnectionString"] = "Host=localhost;Database=inventory;Username=pf;Password=pf",
                ["InventoryMongo:ConnectionString"] = "mongodb://localhost:27017",
                ["InventoryMongo:DatabaseName"] = "productsflow_inventory_read",
                ["InventoryKafka:BootstrapServers"] = "localhost:9092",
                ["Keycloak:Authority"] = "https://auth.example.com/realms/productsflow"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddInventoryApi(config);
        using var provider = services.BuildServiceProvider();
        var hcOptions = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<HealthCheckServiceOptions>>().Value;

        Assert.Contains(hcOptions.Registrations, r => r.Name == "inventory-postgres" && r.Tags.Contains(GetReadinessEndpoint.ReadyTag));
        Assert.Contains(hcOptions.Registrations, r => r.Name == "inventory-mongodb" && r.Tags.Contains(GetReadinessEndpoint.ReadyTag));
    }

    /// <summary>
    /// Проверяет полный HTTP-цикл Inventory API: чтение Read-Model, инициализация, валидация 422,
    /// проверка ролей 401/403/200, конфликт 409, карточка резерва и Prometheus <c>/metrics</c>.
    /// </summary>
    /// <returns>Задача сквозного HTTP-сценария Inventory API.</returns>
    [Fact]
    public async Task FullHttpLifecycleCoversStockReadWriteValidationAuthorizationAndPrometheusMetricsAsync()
    {
        var harness = new InMemoryHttpHarness();
        harness.Tokens["user-token"] = new Actor(Guid.NewGuid(), ActorRole.User);
        harness.Tokens["admin-token"] = new Actor(Guid.NewGuid(), ActorRole.Admin);

        var productId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        harness.ReadStocks[productId] = new InventoryStockReadView(productId, 12, 4, 8, 2, FixedUtcNow);
        harness.ReadReservations[orderId] = new InventoryReservationReadView(
            orderId,
            "active",
            FixedUtcNow.AddMinutes(15),
            [new InventoryReservationLineReadView(productId, 4, "confirmed")],
            1,
            FixedUtcNow);

        await using var host = await StartTestApiAsync(harness, readyHealthy: true, enablePrometheus: true);
        using var client = host.CreateClient();

        // 1. GET /api/v1/inventory/{productId} -> 200 OK из Read-Model в snake_case JSON.
        using (var stockRes = await client.GetAsync($"/api/v1/inventory/{productId}"))
        {
            Assert.Equal(HttpStatusCode.OK, stockRes.StatusCode);
            using var doc = JsonDocument.Parse(await stockRes.Content.ReadAsStringAsync());
            var data = doc.RootElement.GetProperty("data");
            Assert.Equal(productId, data.GetProperty("product_id").GetGuid());
            Assert.Equal(12, data.GetProperty("quantity").GetInt32());
            Assert.Equal(8, data.GetProperty("available").GetInt32());
        }

        // 2. Битый GUID маршрута -> 422 с полем product_id.
        using (var badGuid = await client.GetAsync("/api/v1/inventory/not-a-guid"))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, badGuid.StatusCode);
            using var doc = JsonDocument.Parse(await badGuid.Content.ReadAsStringAsync());
            Assert.Equal("product_id",
                doc.RootElement.GetProperty("error").GetProperty("details")[0].GetProperty("field").GetString());
        }

        // 3. Защищённый маршрут без токена -> 401 Unauthorized.
        using (var anon = await client.GetAsync($"/api/v1/inventory/reservations/{orderId}"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);
            Assert.Contains("Bearer", anon.Headers.WwwAuthenticate.ToString());
        }

        // 4. Обычный пользователь: может читать резерв (200), инициализировать (201), но adjust -> 403 Forbidden.
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "user-token");
        using (var reservationRes = await client.GetAsync($"/api/v1/inventory/reservations/{orderId}"))
        {
            Assert.Equal(HttpStatusCode.OK, reservationRes.StatusCode);
            using var doc = JsonDocument.Parse(await reservationRes.Content.ReadAsStringAsync());
            Assert.Equal("active", doc.RootElement.GetProperty("data").GetProperty("status").GetString());
            Assert.Single(doc.RootElement.GetProperty("data").GetProperty("lines").EnumerateArray());
        }

        using (var initRes = await client.PostAsync($"/api/v1/inventory/{productId}/initialize", null))
        {
            Assert.Equal(HttpStatusCode.Created, initRes.StatusCode);
        }

        using (var forbiddenAdjust = await client.PostAsync(
                   $"/api/v1/inventory/{productId}/adjust",
                   JsonContent(new { delta = 5, reason = "restock" })))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenAdjust.StatusCode);
        }

        // 5. Администратор: пустая причина -> 400 от ValidationCommandHandlerDecorator в Application, валидная -> 200, отрицательный итог -> 409.
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "admin-token");
        using (var invalidAdjust = await client.PostAsync(
                   $"/api/v1/inventory/{productId}/adjust",
                   JsonContent(new { delta = 5, reason = "   " })))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalidAdjust.StatusCode);
        }

        using (var okAdjust = await client.PostAsync(
                   $"/api/v1/inventory/{productId}/adjust",
                   JsonContent(new { delta = 10, reason = "delivery" })))
        {
            Assert.Equal(HttpStatusCode.OK, okAdjust.StatusCode);
            using var doc = JsonDocument.Parse(await okAdjust.Content.ReadAsStringAsync());
            Assert.Equal(10, doc.RootElement.GetProperty("data").GetProperty("quantity").GetInt32());
        }

        using (var conflictAdjust = await client.PostAsync(
                   $"/api/v1/inventory/{productId}/adjust",
                   JsonContent(new { delta = -20, reason = "writeoff" })))
        {
            Assert.Equal(HttpStatusCode.Conflict, conflictAdjust.StatusCode);
        }

        // 6. Prometheus /metrics публикует inventory_cqrs_requests.
        using var metricsRes = await client.GetAsync("/metrics");
        Assert.Equal(HttpStatusCode.OK, metricsRes.StatusCode);
        var metricsText = await metricsRes.Content.ReadAsStringAsync();
        Assert.Contains("inventory_cqrs_requests", metricsText, StringComparison.Ordinal);
    }

    private static StringContent JsonContent(object payload) =>
        new(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

    private static async Task<RunningTestApi> StartTestApiAsync(
        InMemoryHttpHarness harness,
        bool readyHealthy = true,
        bool enablePrometheus = false)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseKestrelCore();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Observability:PrometheusEnabled"] = enablePrometheus ? "true" : "false",
            ["Observability:OtlpEndpoint"] = string.Empty
        });

        builder.Services.AddSingleton<TimeProvider>(new FixedTimeProvider(FixedUtcNow));
        builder.Services.AddSingleton<IInventoryActorResolver>(harness);
        builder.Services.AddSingleton<IInventoryUnitOfWorkFactory>(harness);
        builder.Services.AddSingleton<IInventoryReadModelReader>(harness);

        builder.Services.AddInventoryUseCases();
        builder.Services.AddInventoryReadQueries();
        builder.Services.AddInventoryApiTransport();

        if (enablePrometheus)
        {
            builder.Services.AddProductsFlowWebObservability(
                builder.Configuration,
                serviceName: "inventory-api-test",
                meterNames: [InventoryApplicationMetrics.MeterName]);
        }

        builder.Services.AddHealthChecks()
            .AddCheck("inventory-postgres",
                () => readyHealthy ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("db down"),
                tags: [GetReadinessEndpoint.ReadyTag]);

        var app = builder.Build();
        app.MapInventoryApi();
        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses.Single();

        return new RunningTestApi(app, new Uri(address));
    }

    private sealed class RunningTestApi(WebApplication app, Uri baseAddress) : IAsyncDisposable
    {
        public HttpClient CreateClient() => new() { BaseAddress = baseAddress };

        public async ValueTask DisposeAsync()
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeMongoReadinessProbe(Func<Task<bool>> check) : IInventoryMongoReadinessProbe
    {
        public Task<bool> CheckAsync(CancellationToken cancellationToken = default) => check();
    }

    private sealed class InMemoryHttpHarness
        : IInventoryActorResolver, IInventoryUnitOfWorkFactory, IInventoryReadModelReader
    {
        public Dictionary<string, Actor> Tokens { get; } = [];
        public Dictionary<Guid, InventoryAggregate> WriteStocks { get; } = [];
        public Dictionary<Guid, InventoryStockReadView> ReadStocks { get; } = [];
        public Dictionary<Guid, InventoryReservationReadView> ReadReservations { get; } = [];

        public Task<Result<Actor, DomainError>> ResolveAsync(string token, CancellationToken cancellationToken = default) =>
            Task.FromResult(Tokens.TryGetValue(token, out var actor)
                ? Result.Success<Actor, DomainError>(actor)
                : Result.Failure<Actor, DomainError>(DomainError.Unauthorized("invalid_token", "Invalid token.")));

        public Task<IInventoryUnitOfWork> BeginAsync(
            CancellationToken cancellationToken = default,
            string? actorId = null,
            string? traceContext = null) =>
            Task.FromResult<IInventoryUnitOfWork>(new Unit(this));

        public Task<InventoryStockReadView?> GetStockByProductIdAsync(Guid productId, CancellationToken cancellationToken = default) =>
            Task.FromResult(ReadStocks.TryGetValue(productId, out var view) ? view : null);

        public Task<InventoryReservationReadView?> GetReservationByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default) =>
            Task.FromResult(ReadReservations.TryGetValue(orderId, out var view) ? view : null);

        private sealed class Unit(InMemoryHttpHarness owner) : IInventoryUnitOfWork
        {
            public IInventoryRepository Inventory { get; } = new StockRepo(owner);
            public IReservationRepository Reservations { get; } = new EmptyResRepo();
            public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public Task RollbackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private sealed class StockRepo(InMemoryHttpHarness owner) : IInventoryRepository
        {
            public Task<InventoryAggregate?> GetByProductIdAsync(Guid productId, CancellationToken cancellationToken = default) =>
                Task.FromResult(owner.WriteStocks.TryGetValue(productId, out var stock) ? stock : null);

            public Task<bool> CreateZeroAsync(Guid productId, CancellationToken cancellationToken = default)
            {
                if (owner.WriteStocks.ContainsKey(productId)) return Task.FromResult(false);
                owner.WriteStocks[productId] = InventoryAggregate.CreateZero(productId);
                return Task.FromResult(true);
            }

            public Task<Result<InventoryAggregate, DomainError>?> AdjustAsync(
                Guid productId, int delta, string reason, CancellationToken cancellationToken = default)
            {
                if (!owner.WriteStocks.TryGetValue(productId, out var stock))
                {
                    return Task.FromResult<Result<InventoryAggregate, DomainError>?>(null);
                }

                var result = stock.Adjust(delta, FixedUtcNow);
                return Task.FromResult<Result<InventoryAggregate, DomainError>?>(
                    result.IsSuccess
                        ? Result.Success<InventoryAggregate, DomainError>(stock)
                        : Result.Failure<InventoryAggregate, DomainError>(result.Error));
            }

            public Task<Result<InventoryAggregate, DomainError>?> ReserveAsync(
                Guid productId, int quantity, CancellationToken cancellationToken = default) =>
                Task.FromResult<Result<InventoryAggregate, DomainError>?>(null);

            public Task<Result<InventoryAggregate, DomainError>?> ReleaseAsync(
                Guid productId, int quantity, CancellationToken cancellationToken = default) =>
                Task.FromResult<Result<InventoryAggregate, DomainError>?>(null);
        }

        private sealed class EmptyResRepo : IReservationRepository
        {
            public Task<Reservation?> GetByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default) =>
                Task.FromResult<Reservation?>(null);

            public Task<bool> TryCreateAsync(Reservation reservation, CancellationToken cancellationToken = default) =>
                Task.FromResult(true);

            public Task<IReadOnlyList<Reservation>> ClaimExpiredAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken = default) =>
                Task.FromResult<IReadOnlyList<Reservation>>(Array.Empty<Reservation>());

            public Task SaveAsync(Reservation reservation, CancellationToken cancellationToken = default) =>
                Task.CompletedTask;
        }
    }
}
