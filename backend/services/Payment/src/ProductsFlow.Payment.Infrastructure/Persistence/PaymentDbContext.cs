using Microsoft.EntityFrameworkCore;
using EFCore.PostgresExtensions.Extensions;
using Microsoft.EntityFrameworkCore.Storage;
using ProductsFlow.Payment.Infrastructure.Persistence.Models;

namespace ProductsFlow.Payment.Infrastructure.Persistence;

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
