using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Contracts.Sagas;
using ProductsFlow.Order.Domain.DomainServices;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Snapshots;
using OrderAggregate = ProductsFlow.Order.Domain.Aggregates.Order;

namespace ProductsFlow.Order.Application.Checkout;

/// <summary>
/// Оформляет серверную корзину и атомарно запускает MassTransit-сагу; повтор не запрашивает цены заново.
/// </summary>
/// <param name="transactions">Фабрика общей транзакции checkout и outbox.</param>
/// <param name="catalog">Источник авторитетных цен и доступности товара.</param>
/// <param name="clock">Часы создания заказа и ключа идемпотентности.</param>
public sealed class CheckoutCommandHandler(
    ICheckoutTransactionFactory transactions,
    ICheckoutQuoteProvider catalog,
    TimeProvider clock)
{
    /// <summary>
    /// Блокирует корзину, проверяет повтор, получает цены и фиксирует заказ вместе с запуском саги.
    /// </summary>
    /// <param name="command">Покупатель, ключ оформления и токены каталога и PSP; <c>null</c> недопустим.</param>
    /// <param name="cancellationToken">Токен отмены транзакции и запросов цен.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — снимок нового или ранее созданного заказа либо доменная ошибка без фиксации изменений.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="command"/> равен <c>null</c>.</exception>
    /// <exception cref="InvalidOperationException">Сохранённый ключ ссылается на отсутствующий заказ.</exception>
    /// <exception cref="OverflowException">Сумма заказа не помещается в <see cref="long"/>.</exception>
    /// <remarks>Запросы цен выполняются под блокировкой корзины. Ошибки БД или внешнего адаптера распространяются вызывающей стороне и отменяют транзакцию.</remarks>
    public async Task<Result<OrderState, DomainError>> HandleAsync(CheckoutCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Actor.Id == Guid.Empty || string.IsNullOrWhiteSpace(command.IdempotencyKey)
                                           || string.IsNullOrWhiteSpace(command.BearerToken) ||
                                           string.IsNullOrWhiteSpace(command.PaymentMethodToken))
        {
            return Result.Failure<OrderState, DomainError>(CheckoutErrors.InvalidCheckoutRequest());
        }

        await using var transaction = await transactions.BeginAsync(cancellationToken);
        var cart = await transaction.Carts.GetLockedForUserAsync(command.Actor.Id, cancellationToken);
        if (cart is null || cart.Lines.Count == 0)
        {
            return Result.Failure<OrderState, DomainError>(CheckoutErrors.EmptyCart());
        }

        var fingerprint = CheckoutFingerprint.Compute(cart.Lines);
        var existing =
            await transaction.IdempotencyKeys.GetAsync(command.Actor.Id, command.IdempotencyKey, cancellationToken);
        if (existing is not null)
        {
            if (existing.RequestFingerprint != fingerprint)
            {
                return Result.Failure<OrderState, DomainError>(CheckoutErrors.IdempotencyKeyConflict());
            }

            var previous = await transaction.Orders.GetByIdAsync(existing.OrderId, cancellationToken)
                           ?? throw new InvalidOperationException(
                               "The checkout idempotency key refers to a missing order.");
            return Result.Success<OrderState, DomainError>(previous.Snapshot());
        }

        if (cart.HasLockedLines)
        {
            return Result.Failure<OrderState, DomainError>(CheckoutErrors.LineLocked());
        }

        var lines = new List<OrderLine>();
        foreach (var line in cart.Lines)
        {
            var quote = await catalog.GetUnitPriceKopecksAsync(line.ProductId, line.Quantity, command.BearerToken,
                cancellationToken);
            if (quote.IsFailure)
            {
                return Result.Failure<OrderState, DomainError>(quote.Error);
            }

            if (quote.Value is <= 0 or > int.MaxValue)
            {
                return Result.Failure<OrderState, DomainError>(CheckoutErrors.InvalidCheckoutQuote());
            }

            var orderLine = OrderLine.Create(Guid.NewGuid(), line.ProductId, line.Quantity, quote.Value);
            if (orderLine.IsFailure)
            {
                return Result.Failure<OrderState, DomainError>(orderLine.Error);
            }

            lines.Add(orderLine.Value);
        }

        var now = clock.GetUtcNow();
        var created = OrderAggregate.Create(Guid.NewGuid(), command.Actor.Id, lines, now);
        if (created.IsFailure)
        {
            return Result.Failure<OrderState, DomainError>(created.Error);
        }

        var order = created.Value;
        _ = order.AuthorizationAmountKopecks();
        var locked = cart.LockForCheckout(order.Id);
        if (locked.IsFailure)
        {
            return Result.Failure<OrderState, DomainError>(locked.Error);
        }

        await transaction.Orders.SaveAsync(order, cancellationToken);
        await transaction.IdempotencyKeys.SaveAsync(
            new(command.Actor.Id, command.IdempotencyKey, fingerprint, order.Id, now), cancellationToken);
        await transaction.Carts.SaveAsync(cart, cancellationToken);
        await transaction.EnqueueSagaAsync(new StartOrderSaga(order.Id,
            lines.Select(line => new OrderSagaLine(line.ProductId, line.Quantity, line.UnitPriceKopecks)).ToArray(),
            command.PaymentMethodToken), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Result.Success<OrderState, DomainError>(order.Snapshot());
    }
}
