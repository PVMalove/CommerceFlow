namespace ProductsFlow.Inventory.Domain.ValueObjects;

/// <summary>
/// Допустимые состояния или результаты резерва.
/// </summary>
public enum ReservationStatus
{
    /// <summary>
    /// Резерв действует и ожидает дальнейшей обработки.
    /// </summary>
    Active,

    /// <summary>
    /// Резерв выделен для заказа.
    /// </summary>
    Allocated,

    /// <summary>
    /// Товары освобождены вручную.
    /// </summary>
    Released,

    /// <summary>
    /// Срок действия истёк.
    /// </summary>
    Expired
}
