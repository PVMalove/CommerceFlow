namespace ProductsFlow.Catalog.Domain.Enums;

/// <summary>
/// Жизненный статус товара в каталоге, исключающий невозможные комбинации активности и удаления.
/// </summary>
public enum ProductStatus
{
    /// <summary>
    /// Товар активен и может отображаться на витрине и участвовать в checkout.
    /// </summary>
    Active = 1,

    /// <summary>
    /// Товар временно скрыт с публичной витрины, но доступен владельцу и администратору.
    /// </summary>
    Inactive = 2,

    /// <summary>
    /// Товар терминально удалён; история событий и аудит сохраняются.
    /// </summary>
    Deleted = 3
}
