namespace ProductsFlow.Catalog.Domain.Enums;

/// <summary>
/// Типы действий журнала аудита товара (обычный <c>enum</c> без поведения — 4 байта, без накладных расходов Smart Enum).
/// </summary>
public enum ProductAuditAction
{
    /// <summary>
    /// Создание товара (<c>created</c>).
    /// </summary>
    Created = 1,

    /// <summary>
    /// Обновление атрибутов товара (<c>updated</c>).
    /// </summary>
    Updated = 2,

    /// <summary>
    /// Активация товара (<c>activated</c>).
    /// </summary>
    Activated = 3,

    /// <summary>
    /// Деактивация товара (<c>deactivated</c>).
    /// </summary>
    Deactivated = 4,

    /// <summary>
    /// Удаление товара (<c>deleted</c>).
    /// </summary>
    Deleted = 5,

    /// <summary>
    /// Загрузка или замена изображения товара (<c>image_updated</c>).
    /// </summary>
    ImageUpdated = 6,

    /// <summary>
    /// Удаление изображения товара (<c>image_deleted</c>).
    /// </summary>
    ImageDeleted = 7
}
