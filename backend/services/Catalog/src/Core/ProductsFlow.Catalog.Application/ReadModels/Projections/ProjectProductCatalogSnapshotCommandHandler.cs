using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Domain.Errors;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.ReadModels.Projections;

/// <summary>
/// Обновляет часть карточки из <c>Catalog</c> в выделенной PostgreSQL Read-Model БД с защитой по <c>SearchRevision</c>.
/// </summary>
/// <param name="projector">Запись проекций PostgreSQL Read-Model БД.</param>
public sealed class ProjectProductCatalogSnapshotCommandHandler(ICatalogProductCardProjector projector)
    : ICommandHandler<ProjectProductCatalogSnapshotCommand>
{
    /// <inheritdoc />
    public async Task<UnitResult<DomainError>> Handle(
        ProjectProductCatalogSnapshotCommand command,
        CancellationToken cancellationToken)
    {
        if (command.ProductId.IsEmpty)
        {
            return UnitResult.Failure(ProductErrors.InvalidProductId());
        }

        if (command.Snapshot is null)
        {
            if (command.TenantId is { } tenantId)
            {
                await projector.MarkDeletedInTenantAsync(tenantId, command.ProductId, command.SearchRevision,
                    cancellationToken);
            }
            else
            {
                await projector.MarkDeletedAsync(command.ProductId, command.SearchRevision, cancellationToken);
            }
        }
        else
        {
            await projector.UpsertCatalogSnapshotAsync(command.Snapshot, cancellationToken);
        }

        return UnitResult.Success<DomainError>();
    }
}
