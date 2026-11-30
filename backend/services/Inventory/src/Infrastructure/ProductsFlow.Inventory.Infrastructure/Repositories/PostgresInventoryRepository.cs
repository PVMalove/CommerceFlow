using CSharpFunctionalExtensions;
using EFCore.PostgresExtensions.Extensions;
using Microsoft.EntityFrameworkCore;
using ProductsFlow.Inventory.Domain.DomainEvents;
using ProductsFlow.Inventory.Domain.Repositories;
using ProductsFlow.Inventory.Domain.Snapshots;
using ProductsFlow.Inventory.Infrastructure.Persistence;
using ProductsFlow.Inventory.Infrastructure.Persistence.Models;
using ProductsFlow.Inventory.Infrastructure.Transactions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Persistence.Postgres.EntityFramework;
using InventoryAggregate = ProductsFlow.Inventory.Domain.Aggregates.Inventory;

namespace ProductsFlow.Inventory.Infrastructure.Repositories;

/// <summary>
/// Сохраняет остатки, аудит и outbox в scoped-контексте общей транзакции.
/// </summary>
public sealed class PostgresInventoryRepository : IInventoryRepository
{
    private readonly InventoryDbContext context;
    private readonly InventoryOperationContext operation;
    private readonly ITransactionalEventOutbox outbox;
    private readonly TimeProvider clock;

    /// <summary>
    /// Принимает зависимости транзакционной области Inventory.
    /// </summary>
    /// <param name="context">Общий контекст остатков и резервов.</param>
    /// <param name="operation">Проверенные метаданные текущей операции.</param>
    /// <param name="outbox">Запись сообщений в текущую физическую транзакцию.</param>
    /// <param name="clock">Часы аудита.</param>
    public PostgresInventoryRepository(
        InventoryDbContext context,
        InventoryOperationContext operation,
        ITransactionalEventOutbox outbox,
        TimeProvider clock)
    {
        this.context = context;
        this.operation = operation;
        this.outbox = outbox;
        this.clock = clock;
    }

    /// <inheritdoc />
    public async Task<InventoryAggregate?> GetByProductIdAsync(Guid productId, CancellationToken ct = default)
    {
        var row = await this.context.Inventory
            .AsNoTracking()
            .SingleOrDefaultAsync(inventory => inventory.ProductId == productId, ct);

        if (row is null)
        {
            return null;
        }

        return Restore(row);
    }

    /// <inheritdoc />
    public async Task<bool> CreateZeroAsync(Guid productId, CancellationToken ct = default)
    {
        return await PostgresAtomic.ExecuteAsync(this.context, async () =>
        {
            var inserted = await this.context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                 INSERT INTO inventory (product_id, quantity, reserved, version)
                 VALUES ({productId}, 0, 0, 1)
                 ON CONFLICT (product_id) DO NOTHING
                 """,
                ct);

            if (inserted == 1)
            {
                var snapshotEvent = new InventoryAdjusted(
                    productId,
                    Delta: 0,
                    QuantityAfter: 0,
                    OccurredOnUtc: this.clock.GetUtcNow(),
                    EventId: Guid.NewGuid(),
                    ReservedAfter: 0,
                    ProjectionVersion: 1);

                await this.outbox.AppendAsync([snapshotEvent], this.operation.TraceContext, ct);
            }

            return inserted == 1;
        }, ct);
    }

    /// <inheritdoc />
    public async Task<Result<InventoryAggregate, DomainError>?> AdjustAsync(
        Guid productId,
        int delta,
        string reason,
        CancellationToken ct = default)
    {
        return await ExecuteAtomicAsync(() => AdjustCoreAsync(productId, delta, reason, ct), ct);
    }

    /// <inheritdoc />
    public async Task<Result<InventoryAggregate, DomainError>?> ReserveAsync(
        Guid productId,
        int quantity,
        CancellationToken ct = default)
    {
        return await ExecuteAtomicAsync(
            () => ChangeReservedAsync(productId, inventory => inventory.Reserve(quantity), ct), ct);
    }

    /// <inheritdoc />
    public async Task<Result<InventoryAggregate, DomainError>?> ReleaseAsync(
        Guid productId,
        int quantity,
        CancellationToken ct = default)
    {
        return await ExecuteAtomicAsync(
            () => ChangeReservedAsync(productId, inventory => inventory.Release(quantity), ct), ct);
    }

    private async Task<Result<InventoryAggregate, DomainError>?> AdjustCoreAsync(
        Guid productId,
        int delta,
        string reason,
        CancellationToken cancellationToken)
    {
        var row = await LockAsync(productId, cancellationToken);

        if (row is null)
        {
            return null;
        }

        var inventory = Restore(row);
        var result = inventory.Adjust(delta, this.clock.GetUtcNow());

        if (result.IsFailure)
        {
            return Result.Failure<InventoryAggregate, DomainError>(result.Error);
        }

        if (row.Quantity != inventory.Quantity)
        {
            AddAdjustmentAudit(row, inventory.Quantity, delta, reason);
        }

        row.Quantity = inventory.Quantity;
        row.Version = checked(row.Version + 1);

        await this.context.SaveChangesAsync(cancellationToken);

        var versionedEvents = inventory.Events
            .Select(ev => ev.WithProjectionVersion(row.Version))
            .ToArray();
        await this.outbox.AppendAsync(versionedEvents, this.operation.TraceContext, cancellationToken);

        inventory.PullEvents();

        return Result.Success<InventoryAggregate, DomainError>(inventory);
    }

    private async Task<Result<InventoryAggregate, DomainError>?> ChangeReservedAsync(
        Guid productId,
        Func<InventoryAggregate, UnitResult<DomainError>> change,
        CancellationToken cancellationToken)
    {
        var row = await LockAsync(productId, cancellationToken);

        if (row is null)
        {
            return null;
        }

        var inventory = Restore(row);
        var result = change(inventory);

        if (result.IsFailure)
        {
            return Result.Failure<InventoryAggregate, DomainError>(result.Error);
        }

        var reservedChanged = row.Reserved != inventory.Reserved;
        row.Reserved = inventory.Reserved;
        if (reservedChanged)
        {
            row.Version = checked(row.Version + 1);
        }

        await this.context.SaveChangesAsync(cancellationToken);

        if (reservedChanged)
        {
            // Полный снимок остатков (quantity, reserved, monotonic version) в той же транзакции PostgreSQL,
            // чтобы проекция inventory_stock_views в MongoDB не расходилась при резервировании и освобождении.
            var stockSnapshot = new InventoryAdjusted(
                row.ProductId,
                Delta: 0,
                QuantityAfter: inventory.Quantity,
                OccurredOnUtc: this.clock.GetUtcNow(),
                EventId: Guid.NewGuid(),
                ReservedAfter: inventory.Reserved,
                ProjectionVersion: row.Version);

            await this.outbox.AppendAsync([stockSnapshot], this.operation.TraceContext, cancellationToken);
        }

        return Result.Success<InventoryAggregate, DomainError>(inventory);
    }

    private async Task<InventoryRow?> LockAsync(Guid productId, CancellationToken cancellationToken)
    {
        return await this.context.Inventory
            .Where(inventory => inventory.ProductId == productId)
            .ForUpdate()
            .SingleOrDefaultAsync(cancellationToken);
    }

    private InventoryAggregate Restore(InventoryRow row)
    {
        var state = new InventoryState(row.ProductId, row.Quantity, row.Reserved);
        return InventoryAggregate.Reconstitute(state);
    }

    private void AddAdjustmentAudit(InventoryRow row, int quantity, int delta, string reason)
    {
        var audit = new InventoryAuditRow
        {
            ProductId = row.ProductId,
            ActorUserId = this.operation.ActorId,
            Action = "adjusted",
            Description =
                $"Скорректирован остаток товара {row.ProductId}: {row.Quantity} -> {quantity} (delta={delta:+#;-#;0}, reason={reason})",
            CreatedAt = DateTime.SpecifyKind(this.clock.GetUtcNow().UtcDateTime, DateTimeKind.Unspecified)
        };

        this.context.Audit.Add(audit);
    }

    private async Task<T> ExecuteAtomicAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        try
        {
            return await PostgresAtomic.ExecuteAsync(this.context, action, cancellationToken);
        }
        catch
        {
            this.context.ChangeTracker.Clear();
            throw;
        }
    }
}
