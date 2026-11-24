namespace ProductsFlow.Catalog.Application.Products;

/// <summary>
/// Карточка товара для прикладных ответов; подписанный URL изображения добавляется батчевым обогатителем.
/// </summary>
/// <param name="Id">Идентификатор товара.</param>
/// <param name="Name">Название товара.</param>
/// <param name="Description">Описание товара.</param>
/// <param name="Price">Точная десятичная цена в рублях; для оплаты используется checkout quote в копейках.</param>
/// <param name="Category">Категория товара.</param>
/// <param name="UserId">Идентификатор владельца.</param>
/// <param name="IsActive">Признак активности товара.</param>
/// <param name="ImageUrl">Временный URL изображения либо <c>null</c>, если изображение отсутствует или не запрашивалось.</param>
public sealed record ProductView(
    Guid Id,
    string Name,
    string Description,
    decimal Price,
    string Category,
    Guid UserId,
    bool IsActive,
    string? ImageUrl = null);
