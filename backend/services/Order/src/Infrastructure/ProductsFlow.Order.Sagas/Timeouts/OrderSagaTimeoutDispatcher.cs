using MassTransit;
using EFCore.PostgresExtensions.Extensions;
using EFCore.PostgresExtensions.Enums;
using Microsoft.EntityFrameworkCore;
using ProductsFlow.Order.Contracts.Sagas;
using ProductsFlow.Order.Sagas.Persistence;

namespace ProductsFlow.Order.Sagas.Timeouts;

/// <summary>
/// Преобразует сохранённые сроки ожидания в сообщения; несколько процессов делят работу через SKIP LOCKED.
/// </summary>
/// <param name="context">Контекст EF Core, разделяемый операциями текущей транзакции.</param>
/// <param name="publisher">Транспорт исходящих сообщений с подтверждениями.</param>
/// <param name="clock">Источник текущего времени для сроков отправки и повторов.</param>
/// <param name="options">Параметры контекста или выполнения процесса.</param>
public sealed class OrderSagaTimeoutDispatcher(
    OrderSagaDbContext context,
    IPublishEndpoint publisher,
    TimeProvider clock,
    OrderSagaOptions options)
{
    /// <summary>
    /// Атомарно помечает просроченные таймеры и сохраняет их сообщения в EF Core bus outbox.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — количество таймеров, записанных в outbox; <c>0</c>, если просроченных записей нет.</returns>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        var batchSize = options.TimeoutBatchSize;
        var states = await context.Orders
            .Where(state => !state.IsTerminal && !state.TimeoutDispatched && state.DeadlineUtc <= now)
            .OrderBy(state => state.DeadlineUtc).Take(batchSize).ForUpdate(LockBehavior.SkipLocked)
            .ToListAsync(cancellationToken);
        foreach (var state in states)
        {
            await publisher.Publish(new OrderSagaTimeout(state.CorrelationId, state.TimeoutId),
                publish => publish.MessageId = state.TimeoutId, cancellationToken);
            state.TimeoutDispatched = true;
        }

        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return states.Count;
    }
}
