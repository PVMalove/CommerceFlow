namespace ProductsFlow.Inventory.Application.Reservations.Reserve;

/// <summary>
/// Создаёт единственный бизнес-резерв для заказа; идентичность доставки учитывает транспортный inbox.
/// </summary>
/// <param name="OrderId">Непустой идентификатор заказа.</param>
/// <param name="Lines">Снимок требуемых строк; допускается пустой набор.</param>
public sealed record ReserveInventoryLinesCommand(Guid OrderId, IReadOnlyList<ReservationLineRequest> Lines);
