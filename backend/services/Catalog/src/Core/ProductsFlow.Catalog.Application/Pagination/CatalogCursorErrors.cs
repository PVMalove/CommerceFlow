using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.Application.Pagination;

/// <summary>
/// Ошибки курсорной навигации каталога.
/// </summary>
public static class CatalogCursorErrors
{
    /// <summary>
    /// Возвращает ошибку повреждённого курсора или несовместимой сортировки.
    /// </summary>
    /// <returns>Ошибка валидации поля <c>cursor</c>.</returns>
    public static DomainError InvalidCursor() =>
        DomainError.Validation("invalid_cursor", "Некорректный курсор пагинации", "cursor");
}
