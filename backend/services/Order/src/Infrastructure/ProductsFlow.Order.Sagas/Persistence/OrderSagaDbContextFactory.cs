using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ProductsFlow.Order.Sagas.Persistence;

/// <summary>
/// Создаёт контекст для EF CLI; строка подключения задаётся переменной PRODUCTSFLOW_ORDER_SAGA_CONNECTION.
/// </summary>
public sealed class OrderSagaDbContextFactory : IDesignTimeDbContextFactory<OrderSagaDbContext>
{
    /// <inheritdoc />
    public OrderSagaDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("PRODUCTSFLOW_ORDER_SAGA_CONNECTION")
                               ?? "Host=localhost;Database=productsflow_order;Username=postgres";
        return new OrderSagaDbContext(new DbContextOptionsBuilder<OrderSagaDbContext>().UseNpgsql(connectionString,
            postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "order_saga")).Options);
    }
}
