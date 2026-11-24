namespace ProductsFlow.Kernel.Domain.Pagination;

/// <summary>
/// Курсоры и признаки доступности соседних страниц.
/// </summary>
/// <param name="NextCursor">Курсор следующей страницы либо <c>null</c>, если её нет.</param>
/// <param name="PrevCursor">Курсор предыдущей страницы либо <c>null</c>, если её нет.</param>
/// <param name="HasMore">Признак доступности следующей страницы.</param>
/// <param name="HasPrev">Признак доступности предыдущей страницы.</param>
public sealed record PageInfo(string? NextCursor, string? PrevCursor, bool HasMore, bool HasPrev);
