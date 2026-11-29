namespace ProductsFlow.Storefront.Application.Dtos;

/// <summary>
/// Краткие данные товара для обогащения строки корзины (<c>GET /cart</c>).
/// </summary>
/// <param name="Name">Название товара.</param>
/// <param name="ImageUrl">URL изображения либо <c>null</c>.</param>
public sealed record CartProductDto(string Name, string? ImageUrl);
