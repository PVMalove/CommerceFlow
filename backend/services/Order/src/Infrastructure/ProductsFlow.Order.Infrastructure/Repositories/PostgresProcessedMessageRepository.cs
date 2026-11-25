using Npgsql;
using Microsoft.EntityFrameworkCore;
using ProductsFlow.Order.Infrastructure.Persistence;
using ProductsFlow.Order.Infrastructure.Persistence.Models;
using ProductsFlow.Persistence.Postgres.EntityFramework;

namespace ProductsFlow.Order.Infrastructure.Repositories;

/// <summary>
/// Хранение дедупликации событий в текущей транзакции PostgreSQL.
/// </summary>
/// <param name="connection">Открытое подключение; вызывающая сторона управляет его временем жизни.</param>
/// <param name="transaction">Текущая транзакция; фиксация остаётся обязанностью вызывающей стороны.</param>
public sealed class PostgresProcessedMessageRepository(NpgsqlConnection connection, NpgsqlTransaction transaction)
{
    /// <summary>
    /// Регистрирует сообщение с отдельным пространством идентификаторов для каждого источника.
    /// </summary>
    /// <param name="source">Непустое имя источника; идентификаторы разных источников не пересекаются.</param>
    /// <param name="messageId">Идентификатор сообщения для изменения или дедупликации.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — <c>true</c>, если пара источника и идентификатора вставлена; <c>false</c> для дубликата.</returns>
    /// <exception cref="ArgumentNullException">Требуемая строка равна <c>null</c>.</exception>
    /// <exception cref="ArgumentException">Требуемая строка пуста или состоит из пробелов.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Числовой идентификатор неположителен.</exception>
    public async Task<bool> TryClaimAsync(string source, long messageId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(messageId);
        await using var context =
            new OrderDbContext(new DbContextOptionsBuilder<OrderDbContext>().UseNpgsql(connection).Options);
        await context.Database.UseTransactionAsync(transaction, cancellationToken);
        return await PostgresInsert.TryAddAsync(context,
            new ProcessedMessageRow { Source = source, MessageId = messageId }, "processed_messages_pkey",
            cancellationToken);
    }
}
