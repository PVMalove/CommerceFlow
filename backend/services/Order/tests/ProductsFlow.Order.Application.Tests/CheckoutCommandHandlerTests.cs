using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Security;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Application.Checkout;
using ProductsFlow.Order.Application.Tests.Fakes;
using ProductsFlow.Order.Application.Views;
using CartAggregate = ProductsFlow.Order.Domain.Aggregates.Cart;
using ProductsFlow.Order.Domain.Enums;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Application.Tests;

/// <summary>
/// Модульные тесты сценария оформления заказа <see cref="CheckoutCommand"/> через полный конвейер декораторов.
/// </summary>
public sealed class CheckoutCommandHandlerTests
{
    private static (ServiceProvider Provider, InMemoryOrderApplicationHarness Harness,
        ICommandHandler<CheckoutCommand, OrderView> Handler)
        BuildSut()
    {
        var harness = new InMemoryOrderApplicationHarness();
        var services = new ServiceCollection();
        services.AddSingleton(harness.Clock);
        services.AddSingleton<ICheckoutQuoteProvider>(harness);
        services.AddSingleton<ICheckoutTransactionFactory>(harness);
        services.AddOrderApplication();

        var provider = services.BuildServiceProvider(new ServiceProviderOptions
            { ValidateScopes = true, ValidateOnBuild = true });
        var handler = provider.GetRequiredService<ICommandHandler<CheckoutCommand, OrderView>>();
        return (provider, harness, handler);
    }

    /// <summary>
    /// Проверяет, что валидатор отклоняет невалидный запрос до открытия транзакции БД и обращения к каталогу,
    /// а <see cref="CheckoutCommand.ToString"/> не раскрывает секретные токены.
    /// </summary>
    [Fact]
    public async Task InvalidCheckoutCommandFailsInValidationDecoratorWithoutOpeningTransaction()
    {
        var (provider, harness, handler) = BuildSut();
        await using var _ = provider;

        var invalid = new CheckoutCommand(new Actor(Guid.NewGuid(), ActorRole.User), "", "secret-bearer", "secret-psp");
        Assert.DoesNotContain("secret-bearer", invalid.ToString());
        Assert.DoesNotContain("secret-psp", invalid.ToString());

        var result = await handler.Handle(invalid, CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal("invalid_checkout_request", result.Error.Code);
        Assert.Equal(0, harness.BeginCalls);
        Assert.Equal(0, harness.QuoteCalls);
    }

    /// <summary>
    /// Проверяет оформление корзины, идемпотентный повтор без повторного запроса цен, конфликт ключа и блокировку корзины.
    /// </summary>
    [Fact]
    public async Task CheckoutCreatesOrderLocksCartReplaysIdempotentlyAndDetectsConflicts()
    {
        var (provider, harness, handler) = BuildSut();
        await using var _ = provider;

        var userId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var actor = new Actor(userId, ActorRole.User);
        var command = new CheckoutCommand(actor, "idem-1", "bearer-token", "psp-token");

        var emptyResult = await handler.Handle(command, CancellationToken.None);
        Assert.Equal("empty_cart", emptyResult.Error.Code);

        var cart = CartAggregate.Create(CartId.NewId(), CustomerId.Create(userId).Value,
            InMemoryOrderApplicationHarness.FixedUtcNow).Value;
        var line = cart.AddLine(CartLineId.NewId(), ProductId.Create(productId).Value, LineQuantity.Create(2).Value,
            InMemoryOrderApplicationHarness.FixedUtcNow).Value;
        harness.CartsByUser[userId] = cart;
        harness.QuotesByProductId[productId] = 1250;

        var created = await handler.Handle(command, CancellationToken.None);
        Assert.True(created.IsSuccess);
        Assert.Equal(OrderStatus.Pending, created.Value.Status);
        Assert.Equal(SagaStep.AwaitingReservation, created.Value.Step);
        Assert.Equal(25.00m, created.Value.TotalAmount);
        Assert.Equal(2500L, created.Value.TotalAmountKopecks);
        Assert.Single(harness.EnqueuedSagas);
        Assert.Equal(1, harness.QuoteCalls);
        Assert.Equal(0, harness.MaxActiveTransactionsDuringQuote);
        Assert.True(harness.CartsByUser[userId].HasLockedLines);

        // Идемпотентный повтор возвращает тот же заказ без повторного вызова Catalog.
        var replay = await handler.Handle(command, CancellationToken.None);
        Assert.True(replay.IsSuccess);
        Assert.Equal(created.Value.Id, replay.Value.Id);
        Assert.Equal(1, harness.QuoteCalls);

        // Другой ключ на заблокированной корзине возвращает line_locked.
        var locked = await handler.Handle(command with { IdempotencyKey = "idem-2" }, CancellationToken.None);
        Assert.Equal("line_locked", locked.Error.Code);

        // Изменение корзины при том же ключе идемпотентности даёт конфликт fingerprint.
        harness.CartsByUser[userId].UnlockAll(OrderId.Create(created.Value.Id).Value);
        harness.CartsByUser[userId].UpdateLineQuantity(line.Id, LineQuantity.Create(5).Value);
        var conflict = await handler.Handle(command, CancellationToken.None);
        Assert.Equal("idempotency_key_conflict", conflict.Error.Code);
    }

    /// <summary>
    /// Проверяет отказ оформления при недоступности каталога или некорректной цене без фиксации транзакции.
    /// </summary>
    [Fact]
    public async Task CheckoutRejectsCatalogUnavailableAndInvalidQuotesWithoutCommitting()
    {
        var (provider, harness, handler) = BuildSut();
        await using var _ = provider;

        var userId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        var cart = CartAggregate.Create(CartId.NewId(), CustomerId.Create(userId).Value,
            InMemoryOrderApplicationHarness.FixedUtcNow).Value;
        cart.AddLine(CartLineId.NewId(), ProductId.Create(productId).Value, LineQuantity.Create(1).Value,
            InMemoryOrderApplicationHarness.FixedUtcNow);
        harness.CartsByUser[userId] = cart;

        var command = new CheckoutCommand(new Actor(userId, ActorRole.User), "idem-fail", "bearer", "psp");

        harness.FailCatalog = true;
        var unavailable = await handler.Handle(command, CancellationToken.None);
        Assert.Equal("CATALOG_UNAVAILABLE", unavailable.Error.Code);
        Assert.Equal(0, harness.CommitCalls);

        harness.FailCatalog = false;
        harness.QuotesByProductId[productId] = 0;
        var invalidQuote = await handler.Handle(command, CancellationToken.None);
        Assert.Equal("invalid_checkout_quote", invalidQuote.Error.Code);
        Assert.Equal(0, harness.CommitCalls);
    }
}
