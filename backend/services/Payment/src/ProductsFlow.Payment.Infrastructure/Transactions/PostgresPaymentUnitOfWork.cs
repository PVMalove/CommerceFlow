using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using ProductsFlow.Payment.Domain.Repositories;
using ProductsFlow.Payment.Domain.UnitOfWork;
using ProductsFlow.Payment.Infrastructure.Persistence;
using ProductsFlow.Payment.Infrastructure.Repositories;

namespace ProductsFlow.Payment.Infrastructure.Transactions;

/// <summary>
/// Граница атомарного сохранения репозиториев сервиса; освобождение без фиксации отменяет изменения.
/// </summary>
public sealed class PostgresPaymentUnitOfWork : IPaymentUnitOfWork
{
    private readonly IAsyncDisposable owner;
    private readonly IDbContextTransaction transaction;

    internal PostgresPaymentUnitOfWork(IAsyncDisposable owner, IDbContextTransaction transaction,
        IPaymentAuthorizationRepository payments)
    {
        this.owner = owner;
        this.transaction = transaction;
        Payments = payments;
    }

    /// <summary>
    /// Репозиторий авторизаций в текущей транзакции.
    /// </summary>
    public IPaymentAuthorizationRepository Payments
    {
        get;
    }

    /// <summary>
    /// Открывает транзакцию; освобождение без фиксации отменяет её изменения.
    /// </summary>
    /// <param name="source">Пул подключений PostgreSQL, принадлежащий вызывающей стороне.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — новая транзакция, которую требуется явно зафиксировать либо освободить для отмены.</returns>
    public static async Task<PostgresPaymentUnitOfWork> BeginAsync(NpgsqlDataSource source,
        CancellationToken cancellationToken = default)
    {
        var options = new DbContextOptionsBuilder<PaymentDbContext>().UseNpgsql(source).Options;
        var context = new PaymentDbContext(options);
        try
        {
            var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            return new(context, transaction, new PostgresPaymentAuthorizationRepository(context));
        }
        catch
        {
            await context.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Фиксирует изменения текущей транзакции.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public Task CommitAsync(CancellationToken cancellationToken = default) =>
        transaction.CommitAsync(cancellationToken);

    /// <summary>
    /// Отменяет изменения текущей транзакции.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public Task RollbackAsync(CancellationToken cancellationToken = default) =>
        transaction.RollbackAsync(cancellationToken);

    /// <summary>
    /// Освобождает принадлежащие экземпляру ресурсы.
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
