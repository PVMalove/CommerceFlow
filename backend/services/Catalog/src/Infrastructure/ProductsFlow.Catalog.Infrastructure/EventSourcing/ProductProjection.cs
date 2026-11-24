using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Catalog.Infrastructure.Persistence.Models;

namespace ProductsFlow.Catalog.Infrastructure.EventSourcing;

/// <summary>
/// Отображает предметное состояние в синхронную витрину, не создавая событий и аудита.
/// </summary>
internal sealed class ProductProjection
{
    internal static ProductState ToState(ProductRow row)
    {
        var id = ProductId.Create(row.Id);
        var name = ProductName.Create(row.Name);
        var price = ProductPrice.FromDouble(row.Price);
        var category = ProductCategory.Create(row.Category);
        var ownerId = OwnerId.Create(row.UserId);
        var revision = SearchRevision.Create(row.SearchRevision);

        if (id.IsFailure
            || name.IsFailure
            || price.IsFailure
            || category.IsFailure
            || ownerId.IsFailure
            || revision.IsFailure
            || row.Description is null
            || row.CreatedAt == default)
        {
            throw new InvalidDataException($"Stored product row '{row.Id}' violates domain invariants.");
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

    internal ProductState State(ProductRow row)
    {
        return ToState(row);
    }

    internal ProductRow Create(ProductState state)
    {
        var row = new ProductRow();
        Apply(state, row);
        return row;
    }

    internal void Apply(ProductState state, ProductRow row)
    {
        row.Id = state.Id.Value;
        row.Name = state.Name.Value;
        row.Description = state.Description;
        row.Price = (double)state.Price.Value;
        row.Category = state.Category.Value;
        row.UserId = state.OwnerId.Value;
        row.IsActive = state.IsActive;
        row.SearchRevision = state.SearchRevision.Value;
        row.CreatedAt = state.CreatedAtUtc.ToUniversalTime();
    }
}
