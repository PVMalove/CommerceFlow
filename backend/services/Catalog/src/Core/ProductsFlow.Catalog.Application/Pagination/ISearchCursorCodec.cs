using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.Application.Pagination;

/// <summary>
/// Кодек курсоров <c>search_after</c> для публичного поиска OpenSearch с защитой от подмены сортировки.
/// </summary>
public interface ISearchCursorCodec
{
    /// <summary>
    /// Кодирует позицию поиска в URL-safe Base64.
    /// </summary>
    /// <param name="cursor">Валидный курсор поиска.</param>
    /// <returns>Строка непрозрачного курсора.</returns>
    string Encode(SearchCursor cursor);

    /// <summary>
    /// Декодирует курсор поиска и проверяет совпадение с ожидаемым порядком сортировки.
    /// </summary>
    /// <param name="token">Строка курсора от клиента.</param>
    /// <param name="expectedSort">Разрешённый порядок сортировки текущего запроса.</param>
    /// <returns>Проверенный курсор либо ошибка <c>PRODUCT_SEARCH_INVALID_CURSOR</c>.</returns>
    Result<SearchCursor, DomainError> Decode(string? token, SearchSortOption expectedSort);
}
