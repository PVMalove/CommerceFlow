namespace ProductsFlow.Catalog.Domain.Enums;

/// <summary>
/// Преобразование <see cref="ProductAuditAction"/> в стабильные строковые коды журнала аудита без рефлексии и словарей.
/// </summary>
public static class ProductAuditActionExtensions
{
    /// <summary>
    /// Возвращает стабильное <c>snake_case</c>-имя действия для хранения в журнале аудита и возврата в API.
    /// </summary>
    /// <param name="action">Тип действия аудита.</param>
    /// <returns>Каноническое строковое имя действия.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Передано неизвестное значение <see cref="ProductAuditAction"/>.</exception>
    public static string ToActionName(this ProductAuditAction action)
    {
        return action switch
        {
            ProductAuditAction.Created => "created",
            ProductAuditAction.Updated => "updated",
            ProductAuditAction.Activated => "activated",
            ProductAuditAction.Deactivated => "deactivated",
            ProductAuditAction.Deleted => "deleted",
            ProductAuditAction.ImageUpdated => "image_updated",
            ProductAuditAction.ImageDeleted => "image_deleted",
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unsupported product audit action.")
        };
    }
}
