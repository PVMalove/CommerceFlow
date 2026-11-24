using EFCore.PostgresExtensions.Extensions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ProductsFlow.Persistence.Postgres.EntityFramework.Models;

namespace ProductsFlow.Persistence.Postgres.EntityFramework;

/// <summary>
/// Сопоставляет общие inbox/outbox с EF Core в принадлежащей вызывающей стороне транзакции.
/// </summary>
/// <param name="options">Параметры подключения PostgreSQL.</param>
public sealed class PostgresStorageContext(DbContextOptions<PostgresStorageContext> options) : DbContext(options)
{
    internal DbSet<EventOutboxRow> Events => Set<EventOutboxRow>();
    internal DbSet<CommandInboxRow> Inbox => Set<CommandInboxRow>();

    /// <summary>
    /// Присоединяет контекст к внешнему подключению и транзакции без передачи владения.
    /// </summary>
    /// <param name="connection">Открытое подключение.</param>
    /// <param name="transaction">Транзакция вызывающей стороны.</param>
    /// <param name="cancellationToken">Токен отмены присоединения.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — контекст, освобождение которого не фиксирует и не отменяет внешнюю транзакцию.</returns>
    public static async Task<PostgresStorageContext> AttachAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, CancellationToken cancellationToken = default)
    {
        var context =
            new PostgresStorageContext(new DbContextOptionsBuilder<PostgresStorageContext>().UseNpgsql(connection)
                .Options);
        try
        {
            await context.Database.UseTransactionAsync(transaction, cancellationToken);
            return context;
        }
        catch
        {
            await context.DisposeAsync();
            throw;
        }
    }

    /// <inheritdoc />
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.UseQueryLocks();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PostgresStorageContext).Assembly);
}
