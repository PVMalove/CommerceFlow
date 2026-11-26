namespace ProductsFlow.Inventory.Application.Reservations.Allocate;

/// <summary>
/// Запрашивает выделение живого резерва заказа без повторного изменения складских счётчиков.
/// </summary>
/// <param name="OrderId">Непустой идентификатор заказа.</param>
public sealed record AllocateInventoryReservationCommand(Guid OrderId);
