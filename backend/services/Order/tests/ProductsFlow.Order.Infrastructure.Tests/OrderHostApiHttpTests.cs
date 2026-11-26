using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Order.Application;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Application.Checkout;
using ProductsFlow.Order.Contracts.Sagas;
using ProductsFlow.Order.Domain.Aggregates;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Enums;
using ProductsFlow.Order.Domain.Repositories;
using ProductsFlow.Order.Domain.UnitOfWork;
using ProductsFlow.Order.Domain.ValueObjects;
using ProductsFlow.Order.Host.Api;
using ProductsFlow.Order.Host.Api.Endpoints.Health;
using ProductsFlow.Security.Identity.Abstractions;
using OrderAggregate = ProductsFlow.Order.Domain.Aggregates.Order;

namespace ProductsFlow.Order.Infrastructure.Tests;

/// <summary>
/// Сквозные HTTP-тесты Minimal API хоста <c>ProductsFlow.Order.Host.Api</c> на локальном loopback-порту (без Docker):
/// проверяют REPR-эндпоинты <c>Cart</c>, <c>Checkout</c>, <c>Orders</c>, зонды <c>/health/live</c> и <c>/health/ready</c>,
/// Bearer-аутентификацию, валидацию команд в CQRS-пайплайне <c>Order.Application</c> (<c>400</c>),
/// <c>OrderExceptionMiddleware</c> (<c>422</c>/<c>500</c>) и JSON <c>snake_case</c> сериализацию.
/// </summary>
public sealed class OrderHostApiHttpTests
{
    /// <summary>
    /// Проверяет зонды <c>/health/live</c> и <c>/health/ready</c> (200 healthy и 503 unhealthy) без авторизации.
    /// </summary>
    /// <returns>Задача проверки health-маршрутов.</returns>
    [Fact]
    public async Task HealthProbesReturnExpectedStatusesWithoutAuthorizationAsync()
    {
        var harness = new InMemoryApiHarness();
        await using var host = await StartTestApiAsync(harness, readyHealthy: true);
        using var client = host.CreateClient();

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
    /// Проверяет отказ <c>401 Unauthorized</c> для защищённых маршрутов без Bearer-токена и при невалидном токене.
    /// </summary>
    /// <returns>Задача проверки аутентификации.</returns>
    [Fact]
    public async Task ProtectedEndpointsRequireValidBearerTokenAsync()
    {
        var harness = new InMemoryApiHarness();
        await using var host = await StartTestApiAsync(harness);
        using var client = host.CreateClient();

        using var anonymous = await client.GetAsync("/api/v1/cart");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Contains("Bearer", anonymous.Headers.WwwAuthenticate.ToString());
        using var anonJson = JsonDocument.Parse(await anonymous.Content.ReadAsStringAsync());
        Assert.Equal("UNAUTHORIZED", anonJson.RootElement.GetProperty("error").GetProperty("code").GetString());

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "invalid-token");
        using var invalid = await client.GetAsync("/api/v1/cart");
        Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
    }

    /// <summary>
    /// Проверяет полный HTTP-цикл корзины, checkout (с <c>Idempotency-Key</c>), чтения и отмены заказа,
    /// а также <c>400</c> от <c>ValidationCommandHandlerDecorator</c> в Application, <c>422</c> на битый GUID,
    /// <c>403</c> для чужого пользователя и <c>409</c> после Pivot.
    /// </summary>
    /// <returns>Задача сквозного HTTP-сценария Order API.</returns>
    [Fact]
    public async Task FullHttpLifecycleCoversCartCheckoutOrdersValidationAuthorizationAndPivotConflictAsync()
    {
        var harness = new InMemoryApiHarness();
        var buyerId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        harness.Tokens["buyer-token"] = buyerId;
        harness.Tokens["other-token"] = otherUserId;

        await using var host = await StartTestApiAsync(harness);
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "buyer-token");

        // 1. Валидация команды в Application (отсутствует product_id) -> 400 invalid_product_id из ValidationCommandHandlerDecorator.
        using (var missingField = await client.PostAsync("/api/v1/cart/lines", JsonContent(new { quantity = 2 })))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missingField.StatusCode);
            using var doc = JsonDocument.Parse(await missingField.Content.ReadAsStringAsync());
            Assert.Equal("invalid_product_id", doc.RootElement.GetProperty("error").GetProperty("code").GetString());
        }

        // 2. Добавление, чтение, обновление и битый GUID маршрута корзины.
        var productId = Guid.NewGuid();
        harness.QuotesByProductId[productId] = 2500;

        Guid cartLineId;
        using (var added = await client.PostAsync("/api/v1/cart/lines",
                   JsonContent(new { product_id = productId, quantity = 2 })))
        {
            Assert.Equal(HttpStatusCode.OK, added.StatusCode);
            using var doc = JsonDocument.Parse(await added.Content.ReadAsStringAsync());
            var line = Assert.Single(doc.RootElement.GetProperty("data").GetProperty("lines").EnumerateArray());
            cartLineId = line.GetProperty("id").GetGuid();
            Assert.Equal(2, line.GetProperty("quantity").GetInt32());
        }

        using (var badGuid = await client.PutAsync("/api/v1/cart/lines/not-a-guid", JsonContent(new { quantity = 3 })))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, badGuid.StatusCode);
            using var doc = JsonDocument.Parse(await badGuid.Content.ReadAsStringAsync());
            Assert.Equal("cart_line_id",
                doc.RootElement.GetProperty("error").GetProperty("details")[0].GetProperty("field").GetString());
        }

        using (var updated =
               await client.PutAsync($"/api/v1/cart/lines/{cartLineId}", JsonContent(new { quantity = 3 })))
        {
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
            using var doc = JsonDocument.Parse(await updated.Content.ReadAsStringAsync());
            Assert.Equal(3,
                doc.RootElement.GetProperty("data").GetProperty("lines")[0].GetProperty("quantity").GetInt32());
        }

        // 3. Checkout: missing payment_method_token/idempotency_key -> 400 из Application-пайплайна, valid -> 201 Created.
        using (var missingPsp = await client.PostAsync("/api/v1/orders/checkout", JsonContent(new { })))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missingPsp.StatusCode);
        }

        Guid orderId;
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/orders/checkout"))
        {
            req.Headers.Add("Idempotency-Key", "http-idem-1");
            req.Content = JsonContent(new { payment_method_token = "pm_test_ok" });
            using var checkout = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.Created, checkout.StatusCode);
            using var doc = JsonDocument.Parse(await checkout.Content.ReadAsStringAsync());
            var data = doc.RootElement.GetProperty("data");
            orderId = data.GetProperty("id").GetGuid();
            Assert.Equal("pending", data.GetProperty("status").GetString());
            Assert.Equal("awaiting_reservation", data.GetProperty("step").GetString());
            Assert.Equal(75.00m, data.GetProperty("total_amount").GetDecimal());
            Assert.Equal(7500L, data.GetProperty("total_amount_kopecks").GetInt64());
        }

        // 4. GET /api/v1/orders/{orderId}: владелец -> 200, битый GUID -> 422, чужой пользователь -> 403.
        using (var getOk = await client.GetAsync($"/api/v1/orders/{orderId}"))
        {
            Assert.Equal(HttpStatusCode.OK, getOk.StatusCode);
        }

        using (var badOrderGuid = await client.GetAsync("/api/v1/orders/not-a-guid"))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, badOrderGuid.StatusCode);
            using var doc = JsonDocument.Parse(await badOrderGuid.Content.ReadAsStringAsync());
            Assert.Equal("order_id",
                doc.RootElement.GetProperty("error").GetProperty("details")[0].GetProperty("field").GetString());
        }

        using (var otherClient = host.CreateClient())
        {
            otherClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "other-token");
            using var forbidden = await otherClient.GetAsync($"/api/v1/orders/{orderId}");
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }

        // 5. Cancel до Pivot -> 200 OK ("cancelled").
        using (var cancelOk = await client.PostAsync($"/api/v1/orders/{orderId}/cancel", null))
        {
            Assert.Equal(HttpStatusCode.OK, cancelOk.StatusCode);
            using var doc = JsonDocument.Parse(await cancelOk.Content.ReadAsStringAsync());
            Assert.Equal("cancelled", doc.RootElement.GetProperty("data").GetProperty("status").GetString());
        }

        // 6. Cancel после Pivot (AwaitingCapture) -> 409 Conflict.
        var pivotOrder = OrderAggregate.Create(
            OrderId.NewId(),
            CustomerId.Create(buyerId).Value,
            [OrderLine.CreateFromKopecks(Guid.NewGuid(), productId, 1, 1000).Value],
            InMemoryApiHarness.FixedUtcNow).Value;
        pivotOrder.ApplyReservationResult(new HashSet<ProductId> { ProductId.Create(productId).Value });
        pivotOrder.ApplyAuthorizationResult(AuthorizationOutcome.Authorized,
            PaymentAuthorizationId.Create(Guid.NewGuid()).Value);
        pivotOrder.ApplyAllocationResult();
        harness.OrdersById[pivotOrder.Id.Value] = pivotOrder;

        using (var cancelConflict = await client.PostAsync($"/api/v1/orders/{pivotOrder.Id.Value}/cancel", null))
        {
            Assert.Equal(HttpStatusCode.Conflict, cancelConflict.StatusCode);
        }

        // 7. Удаление разблокированной строки корзины -> 200 OK.
        using (var deleted = await client.DeleteAsync($"/api/v1/cart/lines/{cartLineId}"))
        {
            Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        }
    }

    /// <summary>
    /// Проверяет, что <c>OrderExceptionMiddleware</c> перехватывает неожиданные исключения и возвращает безопасный
    /// <c>500 INTERNAL_SERVER_ERROR</c> без раскрытия деталей исключения.
    /// </summary>
    /// <returns>Задача проверки обработки необработанного исключения.</returns>
    [Fact]
    public async Task UnhandledExceptionReturnsSafeInternalServerErrorEnvelopeAsync()
    {
        var harness = new InMemoryApiHarness { ThrowOnBegin = true };
        harness.Tokens["buyer-token"] = Guid.NewGuid();

        await using var host = await StartTestApiAsync(harness);
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "buyer-token");

        using var response = await client.GetAsync("/api/v1/cart");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Injected sensitive failure", body);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal("INTERNAL_SERVER_ERROR", doc.RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    private static StringContent JsonContent(object payload) =>
        new(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

    private static async Task<RunningTestApi> StartTestApiAsync(InMemoryApiHarness harness, bool readyHealthy = true)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        builder.Services.AddSingleton<TimeProvider>(harness.Clock);
        builder.Services.AddSingleton<IAccessTokenVerifier>(harness);
        builder.Services.AddSingleton<ICheckoutQuoteProvider>(harness);
        builder.Services.AddSingleton<ICheckoutTransactionFactory>(harness);
        builder.Services.AddSingleton<ICheckoutUnitOfWorkFactory>(harness);
        builder.Services.AddOrderAllUseCases();
        builder.Services.AddOrderApiTransport();
        builder.Services.AddHealthChecks()
            .AddCheck("order-postgres",
                () => readyHealthy ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("db down"),
                tags: [GetReadinessEndpoint.ReadyTag]);

        var app = builder.Build();
        app.MapOrderApi();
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

    private sealed class InMemoryApiHarness
        : IAccessTokenVerifier, ICheckoutUnitOfWorkFactory, ICheckoutTransactionFactory, ICheckoutQuoteProvider
    {
        public static readonly DateTimeOffset FixedUtcNow = DateTimeOffset.Parse("2026-03-15T12:00:00Z");

        public Dictionary<string, Guid> Tokens
        {
            get;
        } = [];

        public Dictionary<Guid, Cart> CartsByUser
        {
            get;
        } = [];

        public Dictionary<Guid, OrderAggregate> OrdersById
        {
            get;
        } = [];

        public Dictionary<(Guid, string), IdempotencyKeyRecord> KeysByUserAndKey
        {
            get;
        } = [];

        public Dictionary<Guid, long> QuotesByProductId
        {
            get;
        } = [];

        public bool ThrowOnBegin
        {
            get;
            set;
        }

        public TimeProvider Clock
        {
            get;
        } = new FixedTimeProvider(FixedUtcNow);

        public Task<Result<Guid, DomainError>>
            VerifyAsync(string token, CancellationToken cancellationToken = default) =>
            Task.FromResult(Tokens.TryGetValue(token, out var userId)
                ? Result.Success<Guid, DomainError>(userId)
                : Result.Failure<Guid, DomainError>(DomainError.Unauthorized("invalid_token", "Invalid token.")));

        public Task<ICheckoutUnitOfWork> BeginAsync(CancellationToken cancellationToken = default)
        {
            if (ThrowOnBegin)
            {
                throw new InvalidOperationException("Injected sensitive failure");
            }

            return Task.FromResult<ICheckoutUnitOfWork>(new Unit(this));
        }

        Task<ICheckoutTransaction> ICheckoutTransactionFactory.BeginAsync(CancellationToken cancellationToken)
        {
            if (ThrowOnBegin)
            {
                throw new InvalidOperationException("Injected sensitive failure");
            }

            return Task.FromResult<ICheckoutTransaction>(new Unit(this));
        }

        public Task<Result<long, DomainError>> GetUnitPriceKopecksAsync(
            Guid productId, int quantity, string bearerToken, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<long, DomainError>(
                QuotesByProductId.TryGetValue(productId, out var price) ? price : 1000L));

        private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => utcNow;
        }

        private sealed class Unit(InMemoryApiHarness owner) : ICheckoutUnitOfWork, ICheckoutTransaction
        {
            private readonly Dictionary<Guid, Cart> stagedCarts = [];
            private readonly Dictionary<Guid, OrderAggregate> stagedOrders = [];
            private readonly Dictionary<(Guid, string), IdempotencyKeyRecord> stagedKeys = [];

            public ICartRepository Carts => new CartRepo(owner, stagedCarts);
            public IOrderRepository Orders => new OrderRepo(owner, stagedOrders);
            public IIdempotencyKeyRepository IdempotencyKeys => new KeyRepo(owner, stagedKeys);
            public ISagaCommandOutboxRepository SagaCommandOutbox => new NoopOutbox();

            public Task EnqueueSagaAsync(StartOrderSaga message, CancellationToken cancellationToken = default) =>
                Task.CompletedTask;

            public Task CommitAsync(CancellationToken cancellationToken = default)
            {
                foreach (var (k, v) in stagedCarts) owner.CartsByUser[k] = Cart.Reconstitute(v.Snapshot());
                foreach (var (k, v) in stagedOrders) owner.OrdersById[k] = OrderAggregate.Reconstitute(v.Snapshot());
                foreach (var (k, v) in stagedKeys) owner.KeysByUserAndKey[k] = v;
                return Task.CompletedTask;
            }

            public Task RollbackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        private sealed class CartRepo(InMemoryApiHarness owner, Dictionary<Guid, Cart> staged) : ICartRepository
        {
            public Task<Cart> GetOrCreateForUserAsync(Guid userId, CancellationToken cancellationToken = default)
            {
                if (staged.TryGetValue(userId, out var s)) return Task.FromResult(s);
                if (owner.CartsByUser.TryGetValue(userId, out var stored))
                {
                    var copy = Cart.Reconstitute(stored.Snapshot());
                    staged[userId] = copy;
                    return Task.FromResult(copy);
                }

                var created = Cart.Create(CartId.NewId(), CustomerId.Create(userId).Value, FixedUtcNow).Value;
                staged[userId] = created;
                return Task.FromResult(created);
            }

            public Task<Cart?> GetForUserAsync(Guid userId, CancellationToken cancellationToken = default) =>
                GetLockedForUserAsync(userId, cancellationToken);

            public Task<Cart?> GetLockedForUserAsync(Guid userId, CancellationToken cancellationToken = default)
            {
                if (staged.TryGetValue(userId, out var s)) return Task.FromResult<Cart?>(s);
                if (owner.CartsByUser.TryGetValue(userId, out var stored))
                {
                    var copy = Cart.Reconstitute(stored.Snapshot());
                    staged[userId] = copy;
                    return Task.FromResult<Cart?>(copy);
                }

                return Task.FromResult<Cart?>(null);
            }

            public Task<Cart?> GetLineOwnerAsync(Guid lineId, CancellationToken cancellationToken = default) =>
                Task.FromResult<Cart?>(null);

            public Task<Cart?> GetLockedByOrderAsync(Guid orderId, CancellationToken cancellationToken = default)
            {
                var found = owner.CartsByUser.Values.FirstOrDefault(cart =>
                    cart.Lines.Any(line => line.LockedByOrderId?.Value == orderId));
                return found is null
                    ? Task.FromResult<Cart?>(null)
                    : GetLockedForUserAsync(found.UserId.Value, cancellationToken);
            }

            public Task SaveAsync(Cart cart, CancellationToken cancellationToken = default)
            {
                staged[cart.UserId.Value] = cart;
                return Task.CompletedTask;
            }
        }

        private sealed class OrderRepo(InMemoryApiHarness owner, Dictionary<Guid, OrderAggregate> staged)
            : IOrderRepository
        {
            public Task<OrderAggregate?> GetByIdAsync(Guid orderId, CancellationToken cancellationToken = default) =>
                GetLockedByIdAsync(orderId, cancellationToken);

            public Task<OrderAggregate?> GetLockedByIdAsync(Guid orderId, CancellationToken cancellationToken = default)
            {
                if (staged.TryGetValue(orderId, out var s)) return Task.FromResult<OrderAggregate?>(s);
                if (owner.OrdersById.TryGetValue(orderId, out var stored))
                {
                    var copy = OrderAggregate.Reconstitute(stored.Snapshot());
                    staged[orderId] = copy;
                    return Task.FromResult<OrderAggregate?>(copy);
                }

                return Task.FromResult<OrderAggregate?>(null);
            }

            public Task SaveAsync(OrderAggregate order, CancellationToken cancellationToken = default)
            {
                staged[order.Id.Value] = order;
                return Task.CompletedTask;
            }
        }

        private sealed class KeyRepo(InMemoryApiHarness owner, Dictionary<(Guid, string), IdempotencyKeyRecord> staged)
            : IIdempotencyKeyRepository
        {
            public Task<IdempotencyKeyRecord?> GetAsync(Guid userId, string key,
                CancellationToken cancellationToken = default)
            {
                if (staged.TryGetValue((userId, key), out var s)) return Task.FromResult<IdempotencyKeyRecord?>(s);
                owner.KeysByUserAndKey.TryGetValue((userId, key), out var stored);
                return Task.FromResult(stored);
            }

            public Task SaveAsync(IdempotencyKeyRecord record, CancellationToken cancellationToken = default)
            {
                staged[(record.UserId, record.Key)] = record;
                return Task.CompletedTask;
            }
        }

        private sealed class NoopOutbox : ISagaCommandOutboxRepository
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
