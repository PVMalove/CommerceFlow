using ProductsFlow.Inventory.Domain.ValueObjects;

namespace ProductsFlow.Inventory.Application.Reservations.Release;

/// <summary>
/// Освобождает резерв целиком вручную либо по истечении срока.
/// </summary>
/// <param name="OrderId">Непустой идентификатор заказа.</param>
/// <param name="Reason">Проверенная причина освобождения.</param>
public sealed record ReleaseInventoryReservationCommand(Guid OrderId, ReservationReleaseReason Reason);
