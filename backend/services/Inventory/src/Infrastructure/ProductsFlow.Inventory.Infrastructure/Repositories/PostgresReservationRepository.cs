using EFCore.PostgresExtensions.Enums;
using EFCore.PostgresExtensions.Extensions;
using Microsoft.EntityFrameworkCore;
using ProductsFlow.Inventory.Domain.Aggregates;
using ProductsFlow.Inventory.Domain.Entities;
using ProductsFlow.Inventory.Domain.Repositories;
using ProductsFlow.Inventory.Domain.Snapshots;
using ProductsFlow.Inventory.Domain.ValueObjects;
using ProductsFlow.Inventory.Infrastructure.Persistence;
using ProductsFlow.Inventory.Infrastructure.Persistence.Models;
using ProductsFlow.Inventory.Infrastructure.Transactions;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Persistence.Postgres.EntityFramework;

namespace ProductsFlow.Inventory.Infrastructure.Repositories;

/// <summary>
/// Хранит резервы и их события в том же scoped-контексте, что и остатки товара.
/// </summary>
public sealed class PostgresReservationRepository : IReservationRepository
{
    private readonly InventoryDbContext context;
    private readonly InventoryOperationContext operation;
    private readonly ITransactionalEventOutbox outbox;

    /// <summary>
    /// Принимает зависимости общей транзакции резервирования.
    /// </summary>
    /// <param name="context">Контекст остатков и резервов.</param>
    /// <param name="operation">Разрешённые метаданные операции.</param>
    /// <param name="outbox">Запись сообщений в ту же транзакцию.</param>
    public PostgresReservationRepository(
        InventoryDbContext context,
        InventoryOperationContext operation,
        ITransactionalEventOutbox outbox)
    {
        this.context = context;
        this.operation = operation;
        this.outbox = outbox;
    }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">Транзакция для блокировки отсутствует.</exception>
    public async Task<Reservation?> GetByOrderIdAsync(Guid orderId, CancellationToken ct = default)
    {
        EnsureTransaction();

        var row = await this.context.Reservations
            .AsNoTracking()
            .Where(reservation => reservation.OrderId == orderId)
            .ForUpdate()
            .SingleOrDefaultAsync(ct);

        if (row is null)
        {
            return null;
        }

        return await RestoreAsync(row, ct);
    }

    /// <inheritdoc />
    public async Task<bool> TryCreateAsync(Reservation reservation, CancellationToken ct = default)
    {
        var created = await ExecuteAtomicAsync(() => CreateCoreAsync(reservation, ct), ct);

        if (created)
        {
            reservation.PullEvents();
        }

        return created;
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> меньше <c>1</c>.</exception>
    /// <exception cref="InvalidOperationException">Транзакция для блокировки отсутствует.</exception>
    public async Task<IReadOnlyList<Reservation>> ClaimExpiredAsync(
        DateTimeOffset now,
        int limit,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        EnsureTransaction();

        var rows = await this.context.Reservations
            .AsNoTracking()
            .Where(reservation => reservation.Status == "active" && reservation.ExpiresAt <= now)
            .OrderBy(reservation => reservation.ExpiresAt)
            .ThenBy(reservation => reservation.OrderId)
            .Take(limit)
            .ForUpdate(LockBehavior.SkipLocked)
            .ToListAsync(ct);

        if (rows.Count == 0)
        {
            return Array.Empty<Reservation>();
        }

        // Один батчевый запрос строк для всех захваченных резервов вместо N+1 обращений к БД под FOR UPDATE.
        var orderIds = rows.Select(row => row.OrderId).ToArray();
        var allStoredLines = await this.context.ReservationLines
            .AsNoTracking()
            .Where(line => orderIds.Contains(line.ReservationId))
            .OrderBy(line => line.Id)
            .ToListAsync(ct);

        var linesByReservation = new Dictionary<Guid, List<ReservationLineRow>>(rows.Count);
        foreach (var storedLine in allStoredLines)
        {
            if (!linesByReservation.TryGetValue(storedLine.ReservationId, out var bucket))
            {
                bucket = [];
                linesByReservation[storedLine.ReservationId] = bucket;
            }

            bucket.Add(storedLine);
        }

        var reservations = new List<Reservation>(rows.Count);
        foreach (var row in rows)
        {
            linesByReservation.TryGetValue(row.OrderId, out var rowLines);
            reservations.Add(Reconstitute(row, rowLines ?? []));
        }

        return reservations;
    }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">Транзакция отсутствует или сохраняемый резерв не найден.</exception>
    public async Task SaveAsync(Reservation reservation, CancellationToken ct = default)
    {
        await ExecuteAtomicAsync(() => SaveCoreAsync(reservation, ct), ct);
        reservation.PullEvents();
    }

    private async Task<bool> CreateCoreAsync(Reservation reservation, CancellationToken cancellationToken)
    {
        var row = new ReservationRow
        {
            OrderId = reservation.OrderId,
            Status = reservation.Status.ToString().ToLowerInvariant(),
            ExpiresAt = reservation.ExpiresAt.ToUniversalTime(),
            CreatedAt = reservation.CreatedAt.ToUniversalTime(),
            Version = 1
        };

        var created = await PostgresInsert.TryAddAsync(this.context, row, "reservations_pkey", cancellationToken);

        if (!created)
        {
            return false;
        }

        foreach (var line in reservation.Lines)
        {
            var storedLine = new ReservationLineRow
            {
                Id = line.Id,
                ReservationId = reservation.OrderId,
                ProductId = line.ProductId,
                Quantity = line.Quantity,
                Status = line.Status.ToString().ToLowerInvariant()
            };

            this.context.ReservationLines.Add(storedLine);
        }

        await this.context.SaveChangesAsync(cancellationToken);
        var versionedEvents = reservation.Events
            .Select(ev => ev.WithProjectionVersion(row.Version))
            .ToArray();
        await this.outbox.AppendAsync(versionedEvents, this.operation.TraceContext, cancellationToken);

        return true;
    }

    private async Task<bool> SaveCoreAsync(Reservation reservation, CancellationToken cancellationToken)
    {
        var status = reservation.Status.ToString().ToLowerInvariant();
        var row = await this.context.Reservations
            .Where(existing => existing.OrderId == reservation.OrderId)
            .ForUpdate()
            .SingleOrDefaultAsync(cancellationToken);

        if (row is null)
        {
            throw new InvalidOperationException("Reservation must exist before saving.");
        }

        row.Status = status;
        row.Version = checked(row.Version + 1);
        await this.context.SaveChangesAsync(cancellationToken);

        var versionedEvents = reservation.Events
            .Select(ev => ev.WithProjectionVersion(row.Version))
            .ToArray();
        await this.outbox.AppendAsync(versionedEvents, this.operation.TraceContext, cancellationToken);

        return true;
    }

    private async Task<Reservation> RestoreAsync(ReservationRow row, CancellationToken cancellationToken)
    {
        var storedLines = await this.context.ReservationLines
            .AsNoTracking()
            .Where(line => line.ReservationId == row.OrderId)
            .OrderBy(line => line.Id)
            .ToListAsync(cancellationToken);

        return Reconstitute(row, storedLines);
    }

    private Reservation Reconstitute(ReservationRow row, IReadOnlyList<ReservationLineRow> storedLines)
    {
        var lines = new List<ReservationLine>(storedLines.Count);

        foreach (var storedLine in storedLines)
        {
            var status = ParseStatus<ReservationLineStatus>(storedLine.Status);
            var result = ReservationLine.Create(storedLine.Id, storedLine.ProductId, storedLine.Quantity, status);

            if (result.IsFailure)
            {
                throw new InvalidDataException("Stored reservation line violates domain invariants.");
            }

            lines.Add(result.Value);
        }

        var reservationStatus = ParseStatus<ReservationStatus>(row.Status);
        var state = new ReservationState(row.OrderId, reservationStatus, lines, row.ExpiresAt, row.CreatedAt);

        return Reservation.Reconstitute(state);
    }

    private TStatus ParseStatus<TStatus>(string value) where TStatus : struct, Enum
    {
        if (!Enum.TryParse<TStatus>(value, true, out var status) || !Enum.IsDefined(status))
        {
            throw new InvalidDataException("Invalid stored reservation status.");
        }

        return status;
    }

    private void EnsureTransaction()
    {
        if (this.context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Reservation operations require an active transaction.");
        }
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
