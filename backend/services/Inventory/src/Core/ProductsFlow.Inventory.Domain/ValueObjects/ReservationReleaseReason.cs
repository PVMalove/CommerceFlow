namespace ProductsFlow.Inventory.Domain.ValueObjects;

/// <summary>
/// Допустимые состояния или результаты доменной операции.
/// </summary>
public enum ReservationReleaseReason
{
    /// <summary>
    /// Освобождение запрошено явно.
    /// </summary>
    Manual,

    /// <summary>
    /// Срок действия истёк.
    /// </summary>
    Expired
}
