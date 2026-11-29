namespace ProductsFlow.Storefront.Application.Dtos;

/// <summary>
/// Карточка товара в витрине (<c>GET /catalog/products</c>).
/// </summary>
/// <param name="ProductId">UUID товара.</param>
/// <param name="Name">Название товара.</param>
/// <param name="Category">Категория товара.</param>
/// <param name="Price">Цена товара.</param>
/// <param name="ImageUrl">URL изображения товара либо <c>null</c>.</param>
/// <param name="InStock">Признак наличия по проекции Catalog.</param>
public sealed record CatalogItemDto(
    string ProductId,
    string Name,
    string Category,
    MoneyDto Price,
    string? ImageUrl,
    bool InStock);
