using ProductsFlow.Catalog.Domain.Specifications;
using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.Products.Commands;

/// <summary>
/// Удаляет товар после проверки прав вне транзакции БД, сохраняя аудит и tombstone-событие удаления.
/// </summary>
/// <param name="transactions">Фабрика изолированных транзакций Catalog.</param>
/// <param name="authorizer">Проверка субъекта токена и полномочий.</param>
/// <param name="clock">Часы операции для явной передачи времени в доменную модель.</param>
public sealed class DeleteProductCommandHandler(
    ICatalogUnitOfWorkFactory transactions,
    ProductAuthorizer authorizer,
    TimeProvider clock) : ICommandHandler<DeleteProductCommand>
{
    /// <inheritdoc />
    public async Task<UnitResult<DomainError>> Handle(
        DeleteProductCommand command,
        CancellationToken cancellationToken)
    {
        var productId = ProductId.Create(command.ProductId);
        if (productId.IsFailure)
        {
            return UnitResult.Failure(CatalogApplicationErrors.ProductNotFound());
        }

        OwnerId ownerId;
        OwnerSnapshot? writer;
        await using (var readUnit = await transactions.BeginAsync(cancellationToken: cancellationToken))
        {
            var existing = await readUnit.Products.GetSnapshotAsync(productId.Value, cancellationToken);
            if (existing is null)
            {
                return UnitResult.Failure(CatalogApplicationErrors.ProductNotFound());
            }

            ownerId = existing.OwnerId;
            writer = await readUnit.Owners.GetAsync(command.Actor.Id, cancellationToken);
        }

        var hydrated = await authorizer.HydrateWriterAsync(command.Actor, ownerId.Value, writer, cancellationToken);
        if (hydrated.IsFailure)
        {
            return UnitResult.Failure(hydrated.Error);
        }

        await using var unit = await transactions.BeginAsync(
            actorUserId: command.Actor.Id,
            cancellationToken: cancellationToken);

        var access = await authorizer.RequireActiveWriterAsync(
            unit.Owners, command.Actor, ownerId.Value, hydrated.Value, cancellationToken);
        if (access.IsFailure)
        {
            return UnitResult.Failure(access.Error);
        }

        var product = await unit.Products.GetByIdAsync(productId.Value, forUpdate: true, cancellationToken);
        if (product is null)
        {
            return UnitResult.Failure(CatalogApplicationErrors.ProductNotFound());
        }

        var deleted = product.MarkDeleted(clock.GetUtcNow());
        if (deleted.IsFailure)
        {
            return UnitResult.Failure(deleted.Error);
        }

        var saved = await unit.Products.SaveAsync(product, cancellationToken);
        if (saved.IsFailure)
        {
            return UnitResult.Failure(saved.Error);
        }

        await unit.CommitAsync(cancellationToken);
        return UnitResult.Success<DomainError>();
    }
}
