namespace ProductsFlow.Storefront.Application.Dtos;

/// <summary>
/// Детальная карточка товара (<c>GET /catalog/products/{product_id}</c>).
/// </summary>
/// <param name="ProductId">UUID товара.</param>
/// <param name="Name">Название товара.</param>
/// <param name="Category">Категория товара.</param>
/// <param name="Price">Цена товара.</param>
/// <param name="ImageUrl">URL изображения товара либо <c>null</c>.</param>
/// <param name="InStock">Признак наличия по проекции Catalog.</param>
/// <param name="Description">Описание товара.</param>
public sealed record ProductDetailsDto(
    string ProductId,
    string Name,
    string Category,
    MoneyDto Price,
    string? ImageUrl,
    bool InStock,
    string Description);
