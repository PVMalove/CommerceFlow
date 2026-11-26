using Microsoft.EntityFrameworkCore;
using EFCore.PostgresExtensions.Extensions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Repositories;
using ProductsFlow.Order.Domain.Snapshots;
using ProductsFlow.Order.Domain.ValueObjects;
using ProductsFlow.Order.Infrastructure.Persistence;
using ProductsFlow.Order.Infrastructure.Persistence.Models;
using ProductsFlow.Persistence.Postgres.Outbox;
using OrderAggregate = ProductsFlow.Order.Domain.Aggregates.Order;

namespace ProductsFlow.Order.Infrastructure.Repositories;

/// <summary>
/// Хранение заказов в текущей транзакции PostgreSQL.
/// </summary>
/// <param name="context">Контекст EF Core, разделяемый операциями текущей транзакции.</param>
/// <param name="traceContext">Контекст трассировки; <c>null</c> означает его отсутствие.</param>
public sealed class PostgresOrderRepository(OrderDbContext context, string? traceContext = null) : IOrderRepository
{
    /// <summary>
    /// Возвращает запись по идентификатору.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    public Task<OrderAggregate?> GetByIdAsync(Guid orderId, CancellationToken ct = default) =>
        LoadAsync(context.Orders.Where(order => order.Id == orderId), ct);

    /// <summary>
    /// Возвращает заказ с блокировкой до завершения текущей транзакции.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — найденная запись; <c>null</c>, если подходящая запись отсутствует.</returns>
    /// <exception cref="InvalidOperationException">Активная транзакция отсутствует; блокировка вне транзакции недопустима.</exception>
    public Task<OrderAggregate?> GetLockedByIdAsync(Guid orderId, CancellationToken ct = default) =>
        LoadLockedAsync(context.Orders.Where(order => order.Id == orderId).ForUpdate(),
            ct);

    /// <summary>
    /// Сохраняет заказ, строки, переход саги и доменные события в одной транзакции.
    /// </summary>
    /// <param name="order">Заказ с изменениями и накопленными событиями.</param>
    /// <param name="ct">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    /// <exception cref="InvalidOperationException">Активная транзакция отсутствует.</exception>
    public async Task SaveAsync(OrderAggregate order, CancellationToken ct = default)
    {
        var transaction = context.RequireTransaction();
        const string savepoint = "save_order";
        await transaction.CreateSavepointAsync(savepoint, ct);
        try
        {
            await SaveStateAsync(order, ct);
            await PostgresEventOutbox.AppendAsync((NpgsqlConnection)context.Database.GetDbConnection(),
                (NpgsqlTransaction)transaction.GetDbTransaction(), order.Events, traceContext, ct);
            await transaction.ReleaseSavepointAsync(savepoint, ct);
            order.PullEvents();
        }
        catch
        {
            await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
            await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None);
            throw;
        }
        finally
        {
            foreach (var entry in context.ChangeTracker.Entries()
                         .Where(entry => entry.Entity is OrderRow or OrderLineRow or OrderSagaTransitionRow).ToArray())
            {
                entry.State = EntityState.Detached;
            }
        }
    }

    private async Task SaveStateAsync(OrderAggregate order, CancellationToken ct)
    {
        var orderId = order.Id.Value;
        var row = await context.Orders.Where(row => row.Id == orderId).ForUpdate()
            .SingleOrDefaultAsync(ct);
        var status = order.Status.ToString().ToLowerInvariant();
        var step = OrderPersistenceNames.Format(order.Step);
        var transition = row is null || row.Status != status || row.SagaStep != step;
        if (row is null)
        {
            row = new OrderRow
            {
                Id = orderId,
                UserId = order.UserId.Value,
                CreatedAt = order.CreatedAtUtc.ToUniversalTime()
            };
            context.Orders.Add(row);
        }

        row.Status = status;
        row.SagaStep = step;
        row.FailureReason = order.FailureReason;
        row.PaymentAuthorizationId = order.PaymentAuthorizationId?.Value;
        if (transition)
        {
            context.SagaTransitions.Add(new OrderSagaTransitionRow
                { OrderId = orderId, Status = status, SagaStep = step });
        }

        var ids = order.Lines.Select(line => line.Id.Value).ToArray();
        await context.OrderLines.Where(line => line.OrderId == orderId && !ids.Contains(line.Id))
            .ExecuteDeleteAsync(ct);
        var existing = await context.OrderLines.AsNoTracking()
            .Where(line => line.OrderId == orderId && ids.Contains(line.Id)).Select(line => line.Id).ToArrayAsync(ct);
        var existingIds = existing.ToHashSet();
        foreach (var line in order.Lines.Where(line => !existingIds.Contains(line.Id.Value)))
        {
            context.OrderLines.Add(new OrderLineRow
            {
                Id = line.Id.Value,
                OrderId = orderId,
                ProductId = line.ProductId.Value,
                Quantity = line.Quantity.Value,
                UnitPriceKopecks = checked((int)line.UnitPriceKopecks().Value)
            });
        }

        await context.SaveChangesAsync(ct);
    }

    private Task<OrderAggregate?> LoadLockedAsync(IQueryable<OrderRow> query, CancellationToken ct)
    {
        context.RequireTransaction();
        return LoadAsync(query, ct);
    }

    private async Task<OrderAggregate?> LoadAsync(IQueryable<OrderRow> query, CancellationToken ct)
    {
        var row = await query.AsNoTracking().SingleOrDefaultAsync(ct);
        if (row is null)
        {
            return null;
        }

        var lineRows = await context.OrderLines.AsNoTracking().Where(line => line.OrderId == row.Id)
            .OrderBy(line => line.Id)
            .ToListAsync(ct);
        var lines = lineRows
            .Select(line => OrderLine.CreateFromKopecks(line.Id, line.ProductId, line.Quantity, line.UnitPriceKopecks)
                .Value)
            .ToList();
        return OrderAggregate.Reconstitute(new OrderState(
            OrderId.Create(row.Id).Value,
            CustomerId.Create(row.UserId).Value,
            OrderPersistenceNames.ParseStatus(row.Status),
            OrderPersistenceNames.ParseStep(row.SagaStep),
            lines,
            row.FailureReason,
            row.CreatedAt,
            row.PaymentAuthorizationId is { } authorizationId
                ? PaymentAuthorizationId.Create(authorizationId).Value
                : null));
    }
}
