namespace ProductsFlow.Storefront.Application.Dtos;

/// <summary>
/// Метаданные курсорной страницы (<c>{"next_cursor": ...}</c>).
/// </summary>
/// <param name="NextCursor">Непрозрачный курсор следующей страницы либо <c>null</c>.</param>
public sealed record PageMetaDto(string? NextCursor);
