using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Domain.Errors;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.ReadModels.Projections;

/// <summary>
/// Обновляет статистику продаж товара из <c>Order</c> в выделенной PostgreSQL Read-Model БД.
/// </summary>
/// <param name="projector">Запись проекций PostgreSQL Read-Model БД.</param>
public sealed class ProjectOrderSalesCommandHandler(ICatalogProductCardProjector projector)
    : ICommandHandler<ProjectOrderSalesCommand>
{
    /// <inheritdoc />
    public async Task<UnitResult<DomainError>> Handle(
        ProjectOrderSalesCommand command,
        CancellationToken cancellationToken)
    {
        var productId = ProductId.Create(command.ProductId);
        if (productId.IsFailure)
        {
            return UnitResult.Failure(productId.Error);
        }

        if (command.SoldDelta <= 0 || command.OrderEventVersion <= 0)
        {
            return UnitResult.Failure(ProductErrors.InvalidQuantity());
        }

        if (command.SoldAtUtc == default)
        {
            return UnitResult.Failure(ProductErrors.InvalidTimestamp());
        }

        await projector.ApplyOrderCompletedAsync(
            productId.Value,
            command.SoldDelta,
            command.SoldAtUtc,
            command.OrderEventVersion,
            cancellationToken);

        return UnitResult.Success<DomainError>();
    }
}
