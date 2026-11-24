using Npgsql;
using ProductsFlow.Kernel.Platform.Messaging;

namespace ProductsFlow.Persistence.Postgres.Inbox;

/// <summary>
/// Фабрика транзакций PostgreSQL для inbox и обработчика команды.
/// </summary>
/// <param name="dataSource">Пул подключений PostgreSQL, принадлежащий вызывающей стороне.</param>
public sealed class PostgresCommandTransactionFactory(NpgsqlDataSource dataSource) : ICommandTransactionFactory
{
    /// <summary>
    /// Открывает транзакцию; освобождение без фиксации отменяет её изменения.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — новая транзакция, которую требуется явно зафиксировать либо освободить для отмены.</returns>
    public async Task<ICommandTransaction> BeginAsync(CancellationToken cancellationToken)
    {
        var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        try
        {
            return new PostgresCommandTransaction(connection,
                await connection.BeginTransactionAsync(cancellationToken));
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}
