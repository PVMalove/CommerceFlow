namespace ProductsFlow.Kernel.Platform.Pagination;

/// <summary>
/// Номер, размер и общее количество страниц результата.
/// </summary>
/// <param name="PageIndex">Номер страницы в принятой контрактом нумерации.</param>
/// <param name="PageSize">Максимальное число элементов страницы.</param>
/// <param name="Total">Общее число подходящих элементов.</param>
/// <param name="TotalPages">Общее число страниц при выбранном размере.</param>
public sealed record OffsetPageInfo(int PageIndex, int PageSize, int Total, int TotalPages);
