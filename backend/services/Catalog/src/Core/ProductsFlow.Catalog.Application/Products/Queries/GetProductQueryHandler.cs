using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.Services;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.Products.Queries;

/// <summary>
/// Применяет доменную политику <see cref="ProductVisibilityPolicy"/> без раскрытия существования скрытых карточек
/// и без удержания транзакции БД на время HTTP-проверки прав администратора в Identity.
/// </summary>
/// <param name="transactions">Фабрика транзакций чтения Catalog.</param>
/// <param name="authorizer">Проверка актуальных прав администратора.</param>
/// <param name="visibilityPolicy">Доменная политика видимости карточек товара.</param>
/// <param name="mapper">Преобразование агрегата в прикладной ответ.</param>
public sealed class GetProductQueryHandler(
    ICatalogUnitOfWorkFactory transactions,
    ProductAuthorizer authorizer,
    ProductVisibilityPolicy visibilityPolicy,
    ProductViewMapper mapper) : IQueryHandler<GetProductQuery, ProductView>
{
    /// <inheritdoc />
    public async Task<Result<ProductView, DomainError>> Handle(
        GetProductQuery query,
        CancellationToken cancellationToken)
    {
        var productId = ProductId.Create(query.ProductId);
        if (productId.IsFailure)
        {
            return Result.Failure<ProductView, DomainError>(CatalogApplicationErrors.ProductNotFound());
        }

        OwnerId? actorOwnerId = null;
        if (query.Actor is not null)
        {
            var ownerIdResult = OwnerId.Create(query.Actor.Id);
            if (ownerIdResult.IsSuccess)
            {
                actorOwnerId = ownerIdResult.Value;
            }
        }

        var viewer = new Viewer(actorOwnerId, IsAdmin: false);
        ProductState product;
        bool ownerIsActive;

        await using (var unit = await transactions.BeginAsync(cancellationToken: cancellationToken))
        {
            var found = await unit.Products.GetSnapshotAsync(productId.Value, cancellationToken);
            if (found is null)
            {
                return Result.Failure<ProductView, DomainError>(CatalogApplicationErrors.ProductNotFound());
            }

            product = found;
            if (visibilityPolicy.IsVisibleInCatalog(product, viewer, ownerIsActive: false))
            {
                return Result.Success<ProductView, DomainError>(mapper.Map(product));
            }

            var owner = await unit.Owners.GetAsync(product.OwnerId.Value, cancellationToken);
            ownerIsActive = owner?.IsActive == true;
            if (visibilityPolicy.IsVisibleInCatalog(product, viewer, ownerIsActive))
            {
                return Result.Success<ProductView, DomainError>(mapper.Map(product));
            }
        }

        if (query.Actor is not null)
        {
            var admin = await authorizer.IsAdminAsync(query.Actor, cancellationToken);
            if (admin.IsFailure)
            {
                return Result.Failure<ProductView, DomainError>(admin.Error);
            }

            if (admin.Value
                && visibilityPolicy.IsVisibleInCatalog(
                    product,
                    new Viewer(actorOwnerId, IsAdmin: true),
                    ownerIsActive))
            {
                return Result.Success<ProductView, DomainError>(mapper.Map(product));
            }
        }

        return Result.Failure<ProductView, DomainError>(CatalogApplicationErrors.ProductNotFound());
    }
}
