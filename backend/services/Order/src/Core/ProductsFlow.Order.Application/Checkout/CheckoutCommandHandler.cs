using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Application.Views;
using ProductsFlow.Order.Contracts.Sagas;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Services;
using ProductsFlow.Order.Domain.ValueObjects;
using OrderAggregate = ProductsFlow.Order.Domain.Aggregates.Order;

namespace ProductsFlow.Order.Application.Checkout;

/// <summary>
/// Оформляет серверную корзину и атомарно запускает оркестратор саги; повтор с тем же ключом не запрашивает цены заново.
/// </summary>
/// <param name="transactions">Фабрика общей транзакции checkout и outbox запуска саги.</param>
/// <param name="catalog">Источник авторитетных цен и доступности товара.</param>
/// <param name="mapper">Проектор агрегата <see cref="OrderAggregate"/> в <see cref="OrderView"/>.</param>
/// <param name="clock">Часы создания заказа и ключа идемпотентности.</param>
public sealed class CheckoutCommandHandler(
    ICheckoutTransactionFactory transactions,
    ICheckoutQuoteProvider catalog,
    OrderViewMapper mapper,
    TimeProvider clock)
    : ICommandHandler<CheckoutCommand, OrderView>
{
    /// <summary>
    /// Блокирует корзину, проверяет повтор, получает авторитетные цены и фиксирует заказ вместе с постановкой <see cref="StartOrderSaga"/>.
    /// </summary>
    /// <param name="command">Покупатель, ключ оформления и токены каталога и PSP.</param>
    /// <param name="cancellationToken">Обязательный токен отмены транзакции и запросов цен.</param>
    /// <returns>Представление нового или ранее созданного заказа либо доменная/прикладная ошибка.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="command"/> равен <c>null</c>.</exception>
    /// <exception cref="InvalidOperationException">Сохранённый ключ идемпотентности ссылается на отсутствующий заказ.</exception>
    public async Task<Result<OrderView, DomainError>> Handle(
        CheckoutCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.Actor is null
            || command.Actor.Id == Guid.Empty
            || string.IsNullOrWhiteSpace(command.IdempotencyKey)
            || string.IsNullOrWhiteSpace(command.BearerToken)
            || string.IsNullOrWhiteSpace(command.PaymentMethodToken))
        {
            return Result.Failure<OrderView, DomainError>(CheckoutErrors.InvalidCheckoutRequest());
        }

        await using var transaction = await transactions.BeginAsync(cancellationToken);
        var cart = await transaction.Carts.GetLockedForUserAsync(command.Actor.Id, cancellationToken);
        if (cart is null || cart.Lines.Count == 0)
        {
            return Result.Failure<OrderView, DomainError>(CheckoutErrors.EmptyCart());
        }

        var fingerprint = CheckoutFingerprint.Compute(cart.Lines);
        var existing = await transaction.IdempotencyKeys.GetAsync(
            command.Actor.Id,
            command.IdempotencyKey,
            cancellationToken);
        if (existing is not null)
        {
            if (existing.RequestFingerprint != fingerprint)
            {
                return Result.Failure<OrderView, DomainError>(CheckoutErrors.IdempotencyKeyConflict());
            }

            var previous = await transaction.Orders.GetByIdAsync(existing.OrderId, cancellationToken)
                           ?? throw new InvalidOperationException(
                               "The checkout idempotency key refers to a missing order.");
            return Result.Success<OrderView, DomainError>(mapper.Map(previous));
        }

        if (cart.HasLockedLines)
        {
            return Result.Failure<OrderView, DomainError>(CheckoutErrors.LineLocked());
        }

        var lines = new List<OrderLine>(cart.Lines.Count);
        foreach (var line in cart.Lines)
        {
            var quote = await catalog.GetUnitPriceKopecksAsync(
                line.ProductId.Value,
                line.Quantity.Value,
                command.BearerToken,
                cancellationToken);
            if (quote.IsFailure)
            {
                return Result.Failure<OrderView, DomainError>(quote.Error);
            }

            if (quote.Value is <= 0 or > int.MaxValue)
            {
                return Result.Failure<OrderView, DomainError>(CheckoutErrors.InvalidCheckoutQuote());
            }

            var orderLine = OrderLine.CreateFromKopecks(
                Guid.NewGuid(),
                line.ProductId.Value,
                line.Quantity.Value,
                quote.Value);
            if (orderLine.IsFailure)
            {
                return Result.Failure<OrderView, DomainError>(orderLine.Error);
            }

            lines.Add(orderLine.Value);
        }

        var now = clock.GetUtcNow();
        var customerId = CustomerId.Create(command.Actor.Id);
        if (customerId.IsFailure)
        {
            return Result.Failure<OrderView, DomainError>(CheckoutErrors.InvalidCheckoutRequest());
        }

        var created = OrderAggregate.Create(OrderId.NewId(), customerId.Value, lines, now);
        if (created.IsFailure)
        {
            return Result.Failure<OrderView, DomainError>(created.Error);
        }

        var order = created.Value;
        var authorizationAmount = order.AuthorizationAmountKopecks();
        if (authorizationAmount.IsFailure)
        {
            return Result.Failure<OrderView, DomainError>(authorizationAmount.Error);
        }

        var locked = cart.LockForCheckout(order.Id);
        if (locked.IsFailure)
        {
            return Result.Failure<OrderView, DomainError>(locked.Error);
        }

        await transaction.Orders.SaveAsync(order, cancellationToken);
        await transaction.IdempotencyKeys.SaveAsync(
            new(command.Actor.Id, command.IdempotencyKey, fingerprint, order.Id.Value, now),
            cancellationToken);
        await transaction.Carts.SaveAsync(cart, cancellationToken);
        await transaction.EnqueueSagaAsync(
            new StartOrderSaga(
                order.Id.Value,
                lines.Select(line => new OrderSagaLine(
                    line.ProductId.Value,
                    line.Quantity.Value,
                    line.UnitPriceKopecks().Value)).ToArray(),
                command.PaymentMethodToken),
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Result.Success<OrderView, DomainError>(mapper.Map(order));
    }
}
