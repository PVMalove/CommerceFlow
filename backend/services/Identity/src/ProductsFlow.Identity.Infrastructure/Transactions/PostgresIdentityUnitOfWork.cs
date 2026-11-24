using Npgsql;
using ProductsFlow.Identity.Domain.Repositories;
using ProductsFlow.Identity.Domain.UnitOfWork;
using ProductsFlow.Identity.Infrastructure.Repositories;

namespace ProductsFlow.Identity.Infrastructure.Transactions;

/// <summary>
/// Граница атомарного сохранения репозиториев сервиса; освобождение без фиксации отменяет изменения.
/// </summary>
public sealed class PostgresIdentityUnitOfWork : IIdentityUnitOfWork
{
    private readonly NpgsqlConnection connection;
    private readonly NpgsqlTransaction transaction;

    private PostgresIdentityUnitOfWork(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid? actorId,
        string? traceContext)
    {
        this.connection = connection;
        this.transaction = transaction;
        Users = new PostgresUserRepository(connection, transaction, actorId, traceContext);
    }

    /// <summary>
    /// Репозиторий пользователей в текущей транзакции.
    /// </summary>
    public IUserRepository Users
    {
        get;
    }

    /// <summary>
    /// Открывает транзакцию; освобождение без фиксации отменяет её изменения.
    /// </summary>
    /// <param name="source">Пул подключений PostgreSQL, принадлежащий вызывающей стороне.</param>
    /// <param name="actorId">Идентификатор участника, от имени которого изменяются данные; <c>null</c> означает отсутствие значения.</param>
    /// <param name="traceContext">Контекст трассировки; <c>null</c> означает его отсутствие.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — новая транзакция, которую требуется явно зафиксировать либо освободить для отмены.</returns>
    public static async Task<PostgresIdentityUnitOfWork> BeginAsync(NpgsqlDataSource source, Guid? actorId = null,
        string? traceContext = null, CancellationToken cancellationToken = default)
    {
        var connection = await source.OpenConnectionAsync(cancellationToken);
        try
        {
            return new(connection, await connection.BeginTransactionAsync(cancellationToken), actorId, traceContext);
        }
        catch
        {
            await connection.DisposeAsync();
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
            await connection.DisposeAsync();
        }
    }
}
