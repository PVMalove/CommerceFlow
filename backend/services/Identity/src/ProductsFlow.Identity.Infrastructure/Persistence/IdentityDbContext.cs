using EFCore.PostgresExtensions.Extensions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ProductsFlow.Identity.Infrastructure.Persistence.Models;

namespace ProductsFlow.Identity.Infrastructure.Persistence;

/// <summary>
/// Хранит данные сервиса Identity через EF Core в общей транзакции вызывающей стороны.
/// </summary>
/// <param name="options">Параметры PostgreSQL.</param>
public sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options) : DbContext(options)
{
    internal DbSet<UserRow> Users => Set<UserRow>();
    internal DbSet<UserAuditRow> Audit => Set<UserAuditRow>();

    /// <summary>
    /// Присоединяет контекст к внешней транзакции без передачи владения подключением.
    /// </summary>
    /// <param name="connection">Открытое подключение PostgreSQL.</param>
    /// <param name="transaction">Активная транзакция вызывающей стороны.</param>
    /// <param name="cancellationToken">Токен отмены присоединения.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — контекст EF Core с внешней транзакцией.</returns>
    public static async Task<IdentityDbContext> AttachAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        CancellationToken cancellationToken = default)
    {
        var context =
            new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>().UseNpgsql(connection).Options);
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
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(IdentityDbContext).Assembly);
}
