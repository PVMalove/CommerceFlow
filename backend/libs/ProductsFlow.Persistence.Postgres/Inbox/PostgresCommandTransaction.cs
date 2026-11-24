using Npgsql;
using ProductsFlow.Persistence.Postgres.EntityFramework;
using ProductsFlow.Persistence.Postgres.EntityFramework.Models;
using ProductsFlow.Kernel.Platform.Messaging;

namespace ProductsFlow.Persistence.Postgres.Inbox;

internal sealed class PostgresCommandTransaction(NpgsqlConnection connection, NpgsqlTransaction transaction)
    : IPostgresCommandTransaction
{
    /// <summary>
    /// Подключение PostgreSQL, используемое текущей транзакцией; владение остаётся у unit of work.
    /// </summary>
    public NpgsqlConnection Connection => connection;

    /// <summary>
    /// Транзакция PostgreSQL для атомарных записей inbox и бизнес-данных.
    /// </summary>
    public NpgsqlTransaction Transaction => transaction;

    /// <summary>
    /// Вставляет команду в inbox; конкурентный или ранее обработанный дубликат не передаётся обработчику.
    /// </summary>
    /// <param name="command">Конверт команды с ключами корреляции и дедупликации.</param>
    /// <param name="traceContext">Контекст трассировки; <c>null</c> означает его отсутствие.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — <c>true</c> при вставке новой записи; <c>false</c>, если идентификатор уже зарегистрирован.</returns>
    public async Task<bool> TryClaimAsync(CommandEnvelope command, string? traceContext,
        CancellationToken cancellationToken)
    {
        await using var context = await PostgresStorageContext.AttachAsync(connection, transaction, cancellationToken);
        return await PostgresInsert.TryAddAsync(context,
            new CommandInboxRow
            {
                CommandId = command.CommandId, CommandType = command.CommandType, CausationId = command.CausationId,
                CorrelationId = command.CorrelationId, TraceContext = traceContext
            }, "inbox_messages_pkey", cancellationToken);
    }

    /// <summary>
    /// Фиксирует изменения текущей транзакции.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public Task CommitAsync(CancellationToken cancellationToken) => transaction.CommitAsync(cancellationToken);

    /// <summary>
    /// Освобождает принадлежащие экземпляру ресурсы.
    /// </summary>
    /// <returns>Задача <see cref="ValueTask"/>, которая завершается после выполнения операции.</returns>
    public async ValueTask DisposeAsync()
    {
        await transaction.DisposeAsync();
        await connection.DisposeAsync();
    }
}
