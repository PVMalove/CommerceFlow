namespace ProductsFlow.Inventory.Application.Reservations;

/// <summary>
/// Ограничивает срок действия нового резерва до выделения товаров.
/// </summary>
public sealed class InventoryReservationOptions
{
    /// <summary>
    /// Положительный срок резерва в минутах; по умолчанию <c>15</c>.
    /// </summary>
    public int TimeToLiveMinutes
    {
        get;
        set;
    } = 15;
}
