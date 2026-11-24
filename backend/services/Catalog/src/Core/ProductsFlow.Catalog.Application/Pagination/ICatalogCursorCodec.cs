using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.Application.Pagination;

/// <summary>
/// Контракт транспортного формата курсора витрины.
/// </summary>
public interface ICatalogCursorCodec
{
    /// <summary>
    /// Кодирует сортировку, её значение и UUID товара.
    /// </summary>
    /// <param name="cursor">Курсор с датой или конечной ценой, соответствующей сортировке.</param>
    /// <returns>URL-safe Base64 от JSON-массива.</returns>
    string Encode(CatalogListCursor cursor);

    /// <summary>
    /// Восстанавливает курсор и проверяет его сортировку.
    /// </summary>
    /// <param name="token">Курсор либо <c>null</c>, возвращающий ошибку валидации.</param>
    /// <param name="expectedSort">Сортировка текущего запроса.</param>
    /// <returns>Проверенный курсор либо ошибка валидации.</returns>
    Result<CatalogListCursor, DomainError> Decode(string? token, ProductListSortOption expectedSort);
}
