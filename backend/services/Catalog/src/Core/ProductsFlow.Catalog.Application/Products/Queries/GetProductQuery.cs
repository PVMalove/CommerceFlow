using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.Products.Queries;

/// <summary>
/// Запрос карточки товара с учётом политики видимости.
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Actor">Подтверждённый вызывающий либо <c>null</c> для анонимного доступа.</param>
public sealed record GetProductQuery(Guid ProductId, CatalogActor? Actor) : IQuery<ProductView>;
