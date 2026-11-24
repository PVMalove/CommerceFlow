using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.Images.Queries;

/// <summary>
/// Запрос временной подписанной ссылки на изображение видимого товара.
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Actor">Подтверждённый вызывающий либо <c>null</c> для анонимного посетителя.</param>
public sealed record GetProductImageQuery(Guid ProductId, CatalogActor? Actor) : IQuery<ProductImageView>;
