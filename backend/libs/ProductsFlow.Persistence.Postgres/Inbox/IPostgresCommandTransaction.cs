using Npgsql;
using ProductsFlow.Kernel.Platform.Messaging;

namespace ProductsFlow.Persistence.Postgres.Inbox;

// Handlers cast to this interface to execute their mutations and outbox writes in the claim transaction.
/// <summary>
/// Доступ к общему подключению и транзакции PostgreSQL из обработчика команды.
/// </summary>
public interface IPostgresCommandTransaction : ICommandTransaction
{
    /// <summary>
    /// Подключение PostgreSQL, используемое текущей транзакцией; владение остаётся у unit of work.
    /// </summary>
    NpgsqlConnection Connection
    {
        get;
    }

    /// <summary>
    /// Транзакция PostgreSQL для атомарных записей inbox и бизнес-данных.
    /// </summary>
    NpgsqlTransaction Transaction
    {
        get;
    }
}
