using EFCore.PostgresExtensions.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Payment.Persistence.Postgres.Persistence.Models;

namespace Payment.Persistence.Postgres.Persistence;

/// <summary>
/// Модель EF Core сервиса с явно заданными сопоставлениями сущностей.
/// </summary>
/// <param name="options">Параметры контекста или выполнения процесса.</param>
public sealed class PaymentDbContext(DbContextOptions<PaymentDbContext> options) : DbContext(options)
{
    internal DbSet<PaymentAuthorizationRow> Authorizations => Set<PaymentAuthorizationRow>();

    internal IDbContextTransaction RequireTransaction() => Database.CurrentTransaction
                                                           ?? throw new InvalidOperationException(
                                                               "An active payment transaction is required.");

    /// <inheritdoc />
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.UseQueryLocks();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PaymentDbContext).Assembly);
}
