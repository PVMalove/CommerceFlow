namespace ProductsFlow.Order.Domain.Enums;

/// <summary>
/// Причина освобождения резерва товаров на складе.
/// </summary>
public enum ReleaseReason
{
    /// <summary>
    /// Явное освобождение резерва в рамках компенсации саги.
    /// </summary>
    Manual,

    /// <summary>
    /// Автоматическое освобождение по истечении TTL резерва.
    /// </summary>
    Expired
}
