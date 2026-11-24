using Npgsql;
using ProductsFlow.Kernel.Platform.Outbox;

namespace ProductsFlow.Persistence.Postgres.Outbox;

/// <summary>
/// Фабрика транзакций PostgreSQL для блокировки и отправки outbox.
/// </summary>
/// <param name="dataSource">Пул подключений PostgreSQL, принадлежащий вызывающей стороне.</param>
public sealed class PostgresOutboxFactory(NpgsqlDataSource dataSource) : IOutboxTransactionFactory
{
    /// <summary>
    /// Открывает транзакцию; освобождение без фиксации отменяет её изменения.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — новая транзакция, которую требуется явно зафиксировать либо освободить для отмены.</returns>
    public async Task<IOutboxTransaction> BeginAsync(CancellationToken cancellationToken)
    {
        var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        try
        {
            return new PostgresOutboxTransaction(connection, await connection.BeginTransactionAsync(cancellationToken));
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}
