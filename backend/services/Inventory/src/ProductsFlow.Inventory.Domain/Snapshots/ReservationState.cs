using ProductsFlow.Inventory.Domain.Entities;
using ProductsFlow.Inventory.Domain.ValueObjects;

namespace ProductsFlow.Inventory.Domain.Snapshots;

/// <summary>
/// Снимок резерва для восстановления без повторного выполнения операций.
/// </summary>
/// <param name="OrderId">Идентификатор заказа.</param>
/// <param name="Status">Текущее состояние жизненного цикла.</param>
/// <param name="Lines">Строки агрегата, доступные только для чтения.</param>
/// <param name="ExpiresAt">Момент истечения резерва.</param>
/// <param name="CreatedAt">Время создания записи с часовым поясом.</param>
public sealed record ReservationState(
    Guid OrderId,
    ReservationStatus Status,
    IReadOnlyList<ReservationLine> Lines,
    DateTimeOffset ExpiresAt,
    DateTimeOffset CreatedAt);
