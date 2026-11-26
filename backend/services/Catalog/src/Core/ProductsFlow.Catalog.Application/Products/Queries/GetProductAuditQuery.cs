using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.Products.Queries;

/// <summary>
/// Запрос истории изменений товара.
/// </summary>
/// <param name="ProductId">Идентификатор существующего или удалённого товара.</param>
/// <param name="Actor">Подтверждённый вызывающий.</param>
public sealed record GetProductAuditQuery(Guid ProductId, CatalogActor Actor)
    : IQuery<IReadOnlyList<ProductAuditEntry>>
{
    /// <summary>Максимальное число записей на странице.</summary>
    public int Limit
    {
        get;
        init;
    } = 100;

    /// <summary>Идентификатор последней записи предыдущей страницы.</summary>
    public long? BeforeId
    {
        get;
        init;
    }
}
