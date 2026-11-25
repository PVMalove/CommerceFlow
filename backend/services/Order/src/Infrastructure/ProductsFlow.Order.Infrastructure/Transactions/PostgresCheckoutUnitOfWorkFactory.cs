using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Order.Domain.Repositories;
using ProductsFlow.Order.Domain.UnitOfWork;
using ProductsFlow.Order.Infrastructure.Persistence;
using ProductsFlow.Order.Infrastructure.Repositories;

namespace ProductsFlow.Order.Infrastructure.Transactions;

/// <summary>
/// Создание DI-областей и транзакций PostgreSQL для операций сервиса.
/// </summary>
/// <param name="scopeFactory">Фабрика DI-областей с отдельным контекстом на транзакцию.</param>
public sealed class PostgresCheckoutUnitOfWorkFactory(IServiceScopeFactory scopeFactory) : ICheckoutUnitOfWorkFactory
{
    /// <summary>
    /// Открывает транзакцию; освобождение без фиксации отменяет её изменения.
    /// </summary>
    /// <param name="traceContext">Контекст трассировки; <c>null</c> означает его отсутствие.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — новая транзакция, которую требуется явно зафиксировать либо освободить для отмены.</returns>
    public async Task<PostgresCheckoutUnitOfWork> BeginAsync(string? traceContext = null,
        CancellationToken cancellationToken = default)
    {
        var scope = scopeFactory.CreateAsyncScope();
        try
        {
            var services = scope.ServiceProvider;
            services.GetRequiredService<OrderTransactionContext>().TraceContext = traceContext;
            var context = services.GetRequiredService<OrderDbContext>();
            var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            return new PostgresCheckoutUnitOfWork(scope, transaction,
                services.GetRequiredService<ICartRepository>(),
                services.GetRequiredService<IOrderRepository>(),
                services.GetRequiredService<IIdempotencyKeyRepository>(),
                services.GetRequiredService<ISagaCommandOutboxRepository>(),
                services.GetRequiredService<PostgresProcessedMessageRepository>());
        }
        catch
        {
            await scope.DisposeAsync();
            throw;
        }
    }

    async Task<ICheckoutUnitOfWork> ICheckoutUnitOfWorkFactory.BeginAsync(CancellationToken cancellationToken) =>
        await BeginAsync(cancellationToken: cancellationToken);
}
