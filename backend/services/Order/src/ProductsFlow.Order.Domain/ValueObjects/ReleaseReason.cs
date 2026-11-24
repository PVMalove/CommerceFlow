namespace ProductsFlow.Order.Domain.ValueObjects;

/// <summary>
/// Допустимые состояния или результаты доменной операции.
/// </summary>
public enum ReleaseReason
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
