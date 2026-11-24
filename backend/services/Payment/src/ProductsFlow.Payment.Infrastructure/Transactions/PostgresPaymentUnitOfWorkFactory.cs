using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Payment.Domain.Repositories;
using ProductsFlow.Payment.Domain.UnitOfWork;
using ProductsFlow.Payment.Infrastructure.Persistence;

namespace ProductsFlow.Payment.Infrastructure.Transactions;

/// <summary>
/// Создание DI-областей и транзакций PostgreSQL для операций сервиса.
/// </summary>
/// <param name="scopeFactory">Фабрика DI-областей с отдельным контекстом на транзакцию.</param>
public sealed class PostgresPaymentUnitOfWorkFactory(IServiceScopeFactory scopeFactory) : IPaymentUnitOfWorkFactory
{
    /// <summary>
    /// Открывает транзакцию; освобождение без фиксации отменяет её изменения.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — новая транзакция, которую требуется явно зафиксировать либо освободить для отмены.</returns>
    public async Task<IPaymentUnitOfWork> BeginAsync(CancellationToken cancellationToken = default)
    {
        var scope = scopeFactory.CreateAsyncScope();
        try
        {
            var context = scope.ServiceProvider.GetRequiredService<PaymentDbContext>();
            var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            return new PostgresPaymentUnitOfWork(scope, transaction,
                scope.ServiceProvider.GetRequiredService<IPaymentAuthorizationRepository>());
        }
        catch
        {
            await scope.DisposeAsync();
            throw;
        }
    }
}
