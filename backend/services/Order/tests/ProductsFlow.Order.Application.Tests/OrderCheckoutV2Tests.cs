using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Order.Application.Checkout;
using ProductsFlow.Order.Application.Tests.Fakes;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Domain.ValueObjects;
using CartAggregate = ProductsFlow.Order.Domain.Aggregates.Cart;
using Xunit;

namespace ProductsFlow.Order.Application.Tests;

/// <summary>
/// Тесты BFF checkout v2 в <c>Order.Application</c>: <c>cart_version</c>, котировка <see cref="GetCheckoutQuoteQueryHandler"/>,
/// строгий <see cref="CheckoutVersionedCommand"/> (HMAC v2, 7-дневное окно повтора POST, конфликты версии/суммы/ключа)
/// и восстановление результата <see cref="GetCheckoutResultQueryHandler"/>.
/// </summary>
public sealed class OrderCheckoutV2Tests
{
    private static readonly Actor Buyer = new(Guid.Parse("11111111-1111-4111-8111-111111111111"), ActorRole.User);
    private static readonly Guid CoffeeId = Guid.Parse("22222222-2222-4222-8222-222222222222");

    /// <summary>Проверяет котировку, строгий checkout v2, быстрый повтор POST без чтения корзины/Catalog и recovery GET.</summary>
    [Fact]
    public async Task VersionedCheckoutReplaysWithoutCallingCatalogAndRecoversByKey()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero));
        var harness = new InMemoryOrderApplicationHarness();
        var cart = SeedCart(harness, Buyer.Id, CoffeeId, 2);
        harness.QuotesByProductId[CoffeeId] = 150000;

        var quoteHandler = new GetCheckoutQuoteQueryHandler(harness, harness);
        var quote = await quoteHandler.Handle(new GetCheckoutQuoteQuery(Buyer, cart.Version, "token-1"), CancellationToken.None);
        Assert.True(quote.IsSuccess);
        Assert.Equal(300000, quote.Value.TotalKopecks);
        Assert.Equal(cart.Version, quote.Value.CartVersion);

        var checkoutHandler = new CheckoutCommandHandler(harness, harness, new OrderViewMapper(), clock);
        var idempotencyKey = Guid.NewGuid().ToString("D");

        // Первое оформление создаёт заказ (Replayed = false).
        var first = await checkoutHandler.Handle(
            new CheckoutVersionedCommand(Buyer, idempotencyKey, "token-1", "psp_tok_1", cart.Version, 300000, "RUB", "default"),
            CancellationToken.None);
        Assert.True(first.IsSuccess);
        Assert.False(first.Value.Replayed);
        Assert.Equal(300000, first.Value.Order.TotalAmountKopecks);

        var catalogCallsAfterFirst = harness.QuoteCalls;

        // Повтор с теми же параметрами в пределах 7 дней -> Replayed = true, без нового вызова Catalog.
        var replay = await checkoutHandler.Handle(
            new CheckoutVersionedCommand(Buyer, idempotencyKey, "token-1", "psp_tok_1", cart.Version, 300000, "RUB", "default"),
            CancellationToken.None);
        Assert.True(replay.IsSuccess);
        Assert.True(replay.Value.Replayed);
        Assert.Equal(first.Value.Order.Id, replay.Value.Order.Id);
        Assert.Equal(catalogCallsAfterFirst, harness.QuoteCalls);

        // Повтор с тем же ключом, но другим PSP-токеном -> idempotency_key_conflict.
        var conflict = await checkoutHandler.Handle(
            new CheckoutVersionedCommand(Buyer, idempotencyKey, "token-1", "psp_tok_OTHER", cart.Version, 300000, "RUB", "default"),
            CancellationToken.None);
        Assert.True(conflict.IsFailure);
        Assert.Equal("idempotency_key_conflict", conflict.Error.Code);

        // Через 8 дней POST повтор возвращает idempotency_key_expired, но GET /checkout-result продолжает находить заказ!
        clock.Advance(TimeSpan.FromDays(8));
        var expired = await checkoutHandler.Handle(
            new CheckoutVersionedCommand(Buyer, idempotencyKey, "token-1", "psp_tok_1", cart.Version, 300000, "RUB", "default"),
            CancellationToken.None);
        Assert.True(expired.IsFailure);
        Assert.Equal("idempotency_key_expired", expired.Error.Code);

        var recoveryHandler = new GetCheckoutResultQueryHandler(harness, new OrderViewMapper());
        var recovered = await recoveryHandler.Handle(
            new GetCheckoutResultQuery(Buyer, idempotencyKey, "default"),
            CancellationToken.None);
        Assert.True(recovered.IsSuccess);
        Assert.Equal(first.Value.Order.Id, recovered.Value.Id);
    }

    /// <summary>Проверяет отказ при несовпадении cart_version и при изменении цены Catalog (checkout_total_changed).</summary>
    [Fact]
    public async Task VersionedCheckoutRejectsStaleCartVersionAndChangedTotalWithoutSavingKey()
    {
        var harness = new InMemoryOrderApplicationHarness();
        var cart = SeedCart(harness, Buyer.Id, CoffeeId, 2);
        harness.QuotesByProductId[CoffeeId] = 150000;

        var checkoutHandler = new CheckoutCommandHandler(harness, harness, new OrderViewMapper(), harness.Clock);

        // Устаревший cart_version -> cart_version_conflict
        var staleKey = Guid.NewGuid().ToString("D");
        var stale = await checkoutHandler.Handle(
            new CheckoutVersionedCommand(Buyer, staleKey, "token-1", "psp_tok_1", Guid.NewGuid(), 300000, "RUB"),
            CancellationToken.None);
        Assert.True(stale.IsFailure);
        Assert.Equal("cart_version_conflict", stale.Error.Code);

        // Изменение цены в Catalog -> checkout_total_changed без фиксации ключа и без старта саги
        harness.QuotesByProductId[CoffeeId] = 175000;
        var priceKey = Guid.NewGuid().ToString("D");
        var priceChanged = await checkoutHandler.Handle(
            new CheckoutVersionedCommand(Buyer, priceKey, "token-1", "psp_tok_1", cart.Version, 300000, "RUB"),
            CancellationToken.None);
        Assert.True(priceChanged.IsFailure);
        Assert.Equal("checkout_total_changed", priceChanged.Error.Code);
        Assert.Empty(harness.EnqueuedSagas);

        // Recovery по несохранившемуся ключу -> checkout_result_unknown
        var recovery = await new GetCheckoutResultQueryHandler(harness, new OrderViewMapper()).Handle(
            new GetCheckoutResultQuery(Buyer, priceKey),
            CancellationToken.None);
        Assert.True(recovery.IsFailure);
        Assert.Equal("checkout_result_unknown", recovery.Error.Code);
    }

    private static CartAggregate SeedCart(InMemoryOrderApplicationHarness harness, Guid userId, Guid productId, int quantity)
    {
        var cart = CartAggregate.Create(CartId.NewId(), CustomerId.Create(userId).Value, InMemoryOrderApplicationHarness.FixedUtcNow).Value;
        cart.AddLine(CartLineId.NewId(), ProductId.Create(productId).Value, LineQuantity.Create(quantity).Value, InMemoryOrderApplicationHarness.FixedUtcNow);
        harness.CartsByUser[userId] = cart;
        return cart;
    }

    private sealed class MutableTimeProvider(DateTimeOffset current) : TimeProvider
    {
        private DateTimeOffset now = current;
        public void Advance(TimeSpan delta) => now = now.Add(delta);
        public override DateTimeOffset GetUtcNow() => now;
    }
}
