namespace ProductsFlow.Storefront.Application.Dtos;

/// <summary>
/// Карточка товара в выдаче поиска (<c>GET /catalog/search</c>).
/// </summary>
/// <param name="ProductId">UUID товара.</param>
/// <param name="Name">Название товара.</param>
/// <param name="Category">Категория товара.</param>
/// <param name="Price">Цена товара.</param>
/// <param name="ImageUrl">URL изображения товара либо <c>null</c>.</param>
public sealed record SearchItemDto(
    string ProductId,
    string Name,
    string Category,
    MoneyDto Price,
    string? ImageUrl);
