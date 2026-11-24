using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using ProductsFlow.Kernel.Domain.Abstractions;
using ProductsFlow.Kernel.Platform.Outbox;

namespace ProductsFlow.Persistence.Postgres.Outbox;

/// <summary>
/// Присоединяет запись outbox к физической транзакции scoped-контекста сервиса через DI.
/// </summary>
/// <typeparam name="TContext">Контекст бизнес-данных и event store.</typeparam>
/// <param name="context">Контекст с уже открытой транзакцией PostgreSQL.</param>
public sealed class PostgresTransactionalEventOutbox<TContext>(TContext context)
    : ITransactionalEventOutbox where TContext : DbContext
{
    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">Активная транзакция отсутствует.</exception>
    public Task AppendAsync(IReadOnlyList<IDomainEvent> events, string? traceContext = null,
        CancellationToken cancellationToken = default)
    {
        var transaction = context.Database.CurrentTransaction ??
                          throw new InvalidOperationException("An active outbox transaction is required.");
        return PostgresEventOutbox.AppendAsync((NpgsqlConnection)context.Database.GetDbConnection(),
            (NpgsqlTransaction)transaction.GetDbTransaction(), events, traceContext, cancellationToken);
    }
}
