using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Domain.Errors;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.ReadModels.Projections;

/// <summary>
/// Применяет актуальные остатки из <c>Inventory</c> в выделенную PostgreSQL Read-Model БД по монотонной версии.
/// </summary>
/// <param name="projector">Запись проекций PostgreSQL Read-Model БД.</param>
public sealed class ProjectInventoryStockCommandHandler(ICatalogProductCardProjector projector)
    : ICommandHandler<ProjectInventoryStockCommand>
{
    /// <inheritdoc />
    public async Task<UnitResult<DomainError>> Handle(
        ProjectInventoryStockCommand command,
        CancellationToken cancellationToken)
    {
        var productId = ProductId.Create(command.ProductId);
        if (productId.IsFailure)
        {
            return UnitResult.Failure(productId.Error);
        }

        if (command.AvailableStock < 0 || command.ReservedStock < 0 || command.InventoryVersion < 0)
        {
            return UnitResult.Failure(ProductErrors.InvalidQuantity());
        }

        await projector.ApplyInventoryStockAsync(
            productId.Value,
            command.AvailableStock,
            command.ReservedStock,
            command.InventoryVersion,
            cancellationToken);

        return UnitResult.Success<DomainError>();
    }
}
