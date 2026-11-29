using Microsoft.EntityFrameworkCore;
using Npgsql;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Infrastructure.Persistence;
using OrderAggregate = ProductsFlow.Order.Domain.Aggregates.Order;

namespace ProductsFlow.Order.Infrastructure.Repositories;

/// <summary>
/// Read-only хранилище заказов поверх выделенного read-replica пула <see cref="NpgsqlDataSource"/>
/// (с автоматическим fallback на primary) без открытия write-транзакции и блокировок строк.
/// </summary>
/// <param name="readOnlyDataSource">Источник подключений для read-only запросов Order.</param>
public sealed class PostgresOrderReadStore(NpgsqlDataSource readOnlyDataSource) : IOrderReadStore
{
    /// <inheritdoc />
    public async Task<OrderAggregate?> GetByIdAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var options = new DbContextOptionsBuilder<OrderDbContext>()
            .UseNpgsql(readOnlyDataSource)
            .Options;
        await using var context = new OrderDbContext(options);
        var repository = new PostgresOrderRepository(context);
        return await repository.GetByIdAsync(orderId, cancellationToken);
    }
}
