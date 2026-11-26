using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.ReadModels.Projections;

/// <summary>
/// Команда проецирования события <c>Catalog</c> (снимка карточки либо tombstone удаления) в выделенную PostgreSQL Read-Model БД.
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="SearchRevision">Поисковая ревизия события (watermark для защиты от устаревшей доставки).</param>
/// <param name="Snapshot">Актуальный снимок товара либо <c>null</c> для tombstone удаления.</param>
public sealed record ProjectProductCatalogSnapshotCommand(
    ProductId ProductId,
    SearchRevision SearchRevision,
    ProductState? Snapshot) : ICommand
{
    /// <summary>Tenant ресурса или запроса. Null используется для доверенных legacy-операций.</summary>
    public Guid? TenantId
    {
        get;
        init;
    }
}
