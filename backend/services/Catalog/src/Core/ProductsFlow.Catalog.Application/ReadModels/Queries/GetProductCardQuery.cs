using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.ReadModels.Queries;

/// <summary>
/// Запрос обогащённой сборной карточки товара (Catalog + Identity + Inventory + Order)
/// из выделенной PostgreSQL Read-Model БД за один локальный запрос.
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Actor">Подтверждённый вызывающий либо <c>null</c> для публичного чтения.</param>
public sealed record GetProductCardQuery(Guid ProductId, CatalogActor? Actor) : IQuery<CatalogProductCardView>;
