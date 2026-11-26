namespace ProductsFlow.Inventory.Application.Reservations.Reserve;

/// <summary>
/// Задаёт требуемое количество одного товара без переданной клиентом цены.
/// </summary>
/// <param name="ProductId">Непустой идентификатор товара.</param>
/// <param name="Quantity">Положительное число единиц.</param>
public sealed record ReservationLineRequest(Guid ProductId, int Quantity);
