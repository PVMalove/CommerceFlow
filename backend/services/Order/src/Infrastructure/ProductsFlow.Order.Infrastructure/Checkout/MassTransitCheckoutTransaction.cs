using MassTransit;
using Microsoft.EntityFrameworkCore.Storage;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Contracts.Sagas;
using ProductsFlow.Order.Domain.Repositories;
using ProductsFlow.Order.Infrastructure.Persistence;
using ProductsFlow.Order.Sagas.Persistence;

namespace ProductsFlow.Order.Infrastructure.Checkout;

/// <summary>
/// Фиксирует данные checkout и MassTransit bus outbox в одной физической транзакции PostgreSQL.
/// </summary>
/// <param name="owner">DI-область, владеющая контекстами и scoped publisher.</param>
/// <param name="transaction">Общая транзакция двух контекстов EF Core.</param>
/// <param name="orderContext">Контекст корзин, заказов и ключей оформления.</param>
/// <param name="sagaContext">Контекст transactional outbox запуска.</param>
/// <param name="publisher">Scoped endpoint, зарегистрированный через UseBusOutbox.</param>
/// <param name="carts">Репозиторий корзин в общей транзакции.</param>
/// <param name="orders">Репозиторий заказов в общей транзакции.</param>
/// <param name="idempotencyKeys">Репозиторий ключей оформления в общей транзакции.</param>
internal sealed class MassTransitCheckoutTransaction(
    IAsyncDisposable owner,
    IDbContextTransaction transaction,
    OrderDbContext orderContext,
    OrderSagaDbContext sagaContext,
    IPublishEndpoint publisher,
    ICartRepository carts,
    IOrderRepository orders,
    IIdempotencyKeyRepository idempotencyKeys) : ICheckoutTransaction
{
    /// <inheritdoc />
    public ICartRepository Carts
    {
        get;
    } = carts;

    /// <inheritdoc />
    public IOrderRepository Orders
    {
        get;
    } = orders;

    /// <inheritdoc />
    public IIdempotencyKeyRepository IdempotencyKeys
    {
        get;
    } = idempotencyKeys;

    /// <inheritdoc />
    public Task EnqueueSagaAsync(StartOrderSaga message, CancellationToken cancellationToken = default) =>
        publisher.Publish(message, context => context.MessageId = message.CorrelationId, cancellationToken);

    /// <summary>
    /// Сохраняет оба контекста и фиксирует общую транзакцию; outbox становится доступным издателю после фиксации.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены сохранения и фиксации.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        await orderContext.SaveChangesAsync(cancellationToken);
        await sagaContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <inheritdoc />
    public Task RollbackAsync(CancellationToken cancellationToken = default) =>
        transaction.RollbackAsync(cancellationToken);

    /// <summary>
    /// Отменяет незафиксированную транзакцию и освобождает scoped зависимости.
    /// </summary>
    /// <returns>Задача <see cref="ValueTask"/>, которая завершается после выполнения операции.</returns>
    public async ValueTask DisposeAsync()
    {
        try
        {
            await transaction.DisposeAsync();
        }
        finally
        {
            await owner.DisposeAsync();
        }
    }
}
