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
/// Деактивирует товар после проверки прав вне транзакции БД и фиксирует событие деактивации.
/// </summary>
/// <param name="transactions">Фабрика изолированных транзакций Catalog.</param>
/// <param name="authorizer">Проверка субъекта токена и полномочий.</param>
/// <param name="mapper">Преобразование агрегата в прикладной ответ.</param>
/// <param name="clock">Часы операции для явной передачи времени в доменную модель.</param>
public sealed class DeactivateProductCommandHandler(
    ICatalogUnitOfWorkFactory transactions,
    ProductAuthorizer authorizer,
    ProductViewMapper mapper,
    TimeProvider clock) : ICommandHandler<DeactivateProductCommand, ProductView>
{
    /// <inheritdoc />
    public async Task<Result<ProductView, DomainError>> Handle(
        DeactivateProductCommand command,
        CancellationToken cancellationToken)
    {
        var productId = ProductId.Create(command.ProductId);
        if (productId.IsFailure)
        {
            return Result.Failure<ProductView, DomainError>(CatalogApplicationErrors.ProductNotFound());
        }

        OwnerId ownerId;
        OwnerSnapshot? writer;
        await using (var readUnit = await transactions.BeginAsync(cancellationToken: cancellationToken))
        {
            var existing = await readUnit.Products.GetSnapshotAsync(productId.Value, cancellationToken);
            if (existing is null)
            {
                return Result.Failure<ProductView, DomainError>(CatalogApplicationErrors.ProductNotFound());
            }

            ownerId = existing.OwnerId;
            writer = await readUnit.Owners.GetAsync(command.Actor.Id, cancellationToken);
        }

        var hydrated = await authorizer.HydrateWriterAsync(command.Actor, ownerId.Value, writer, cancellationToken);
        if (hydrated.IsFailure)
        {
            return Result.Failure<ProductView, DomainError>(hydrated.Error);
        }

        await using var unit = await transactions.BeginAsync(
            actorUserId: command.Actor.Id,
            cancellationToken: cancellationToken);

        var access = await authorizer.RequireActiveWriterAsync(
            unit.Owners, command.Actor, ownerId.Value, hydrated.Value, cancellationToken);
        if (access.IsFailure)
        {
            return Result.Failure<ProductView, DomainError>(access.Error);
        }

        var product = await unit.Products.GetByIdAsync(productId.Value, forUpdate: true, cancellationToken);
        if (product is null)
        {
            return Result.Failure<ProductView, DomainError>(CatalogApplicationErrors.ProductNotFound());
        }

        var deactivated = product.Deactivate(clock.GetUtcNow());
        if (deactivated.IsFailure)
        {
            return Result.Failure<ProductView, DomainError>(deactivated.Error);
        }

        var saved = await unit.Products.SaveAsync(product, cancellationToken);
        if (saved.IsFailure)
        {
            return Result.Failure<ProductView, DomainError>(saved.Error);
        }

        await unit.CommitAsync(cancellationToken);
        return Result.Success<ProductView, DomainError>(mapper.Map(product));
    }
}
