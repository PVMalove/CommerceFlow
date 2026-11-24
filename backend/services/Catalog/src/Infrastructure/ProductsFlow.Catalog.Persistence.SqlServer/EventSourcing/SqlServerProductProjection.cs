using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence.Models;

namespace ProductsFlow.Catalog.Persistence.SqlServer.EventSourcing;

/// <summary>
/// Преобразует строки MS SQL Server (<see cref="SqlServerProductRow"/>) в доменный снимок <see cref="ProductState"/>.
/// </summary>
internal static class SqlServerProductProjection
{
    internal static ProductState ToState(SqlServerProductRow row)
    {
        var id = ProductId.Create(row.Id);
        var name = ProductName.Create(row.Name);
        var price = ProductPrice.Create(row.Price);
        var category = ProductCategory.Create(row.Category);
        var ownerId = OwnerId.Create(row.UserId);
        var revision = SearchRevision.Create(row.SearchRevision);

        if (id.IsFailure
            || name.IsFailure
            || price.IsFailure
            || category.IsFailure
            || ownerId.IsFailure
            || revision.IsFailure)
        {
            throw new InvalidDataException($"Stored SQL Server product row '{row.Id}' violates domain invariants.");
        }

        return new ProductState(
            id.Value,
            name.Value,
            row.Description,
            price.Value,
            category.Value,
            ownerId.Value,
            row.IsActive ? ProductStatus.Active : ProductStatus.Inactive,
            revision.Value,
            row.CreatedAt);
    }
}
