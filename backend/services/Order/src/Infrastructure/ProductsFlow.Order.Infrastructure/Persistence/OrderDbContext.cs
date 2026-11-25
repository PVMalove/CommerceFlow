using Microsoft.EntityFrameworkCore;
using EFCore.PostgresExtensions.Extensions;
using Microsoft.EntityFrameworkCore.Storage;
using ProductsFlow.Order.Domain.ValueObjects;
using ProductsFlow.Order.Infrastructure.Persistence.Models;

namespace ProductsFlow.Order.Infrastructure.Persistence;

/// <summary>
/// Модель EF Core сервиса с явно заданными сопоставлениями сущностей.
/// </summary>
/// <param name="options">Параметры контекста или выполнения процесса.</param>
public sealed class OrderDbContext(DbContextOptions<OrderDbContext> options) : DbContext(options)
{
    /// <summary>
    /// Записи ключей оформления в текущей транзакции.
    /// </summary>
    public DbSet<IdempotencyKeyRecord> IdempotencyKeys => Set<IdempotencyKeyRecord>();

    internal DbSet<ProcessedMessageRow> ProcessedMessages => Set<ProcessedMessageRow>();
    internal DbSet<CartRow> Carts => Set<CartRow>();
    internal DbSet<CartLineRow> CartLines => Set<CartLineRow>();
    internal DbSet<OrderRow> Orders => Set<OrderRow>();
    internal DbSet<OrderLineRow> OrderLines => Set<OrderLineRow>();
    internal DbSet<OrderSagaTransitionRow> SagaTransitions => Set<OrderSagaTransitionRow>();
    internal DbSet<SagaCommandRow> SagaCommands => Set<SagaCommandRow>();

    internal IDbContextTransaction RequireTransaction() =>
        Database.CurrentTransaction ?? throw new InvalidOperationException("An active order transaction is required.");

    /// <inheritdoc />
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.UseQueryLocks();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(OrderDbContext).Assembly);
    }
}
