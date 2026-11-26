using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.Products.Queries;

/// <summary>
/// Проверяет доступ к истории вне транзакции БД; аудит удалённого товара доступен только активному администратору.
/// </summary>
/// <param name="transactions">Фабрика транзакций Catalog.</param>
/// <param name="authorizer">Проверка владельца и актуальных полномочий администратора.</param>
public sealed class GetProductAuditQueryHandler(
    ICatalogUnitOfWorkFactory transactions,
    ProductAuthorizer authorizer) : IQueryHandler<GetProductAuditQuery, IReadOnlyList<ProductAuditEntry>>
{
    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<ProductAuditEntry>, DomainError>> Handle(
        GetProductAuditQuery query,
        CancellationToken cancellationToken)
    {
        if (query.Limit is < 1 or > 100 || query.BeforeId is <= 0)
        {
            return Result.Failure<IReadOnlyList<ProductAuditEntry>, DomainError>(
                DomainError.Validation("PRODUCT_AUDIT_INVALID_PAGE", "Некорректные параметры страницы аудита"));
        }

        ProductState? product = null;

        await using (var unit = await transactions.BeginAsync(cancellationToken: cancellationToken))
        {
            var productId = ProductId.Create(query.ProductId);
            if (productId.IsSuccess)
            {
                product = await unit.Products.GetSnapshotAsync(productId.Value, cancellationToken);
            }

            if (product is null && !await unit.Audit.ExistsAsync(query.ProductId, cancellationToken))
            {
                return Result.Failure<IReadOnlyList<ProductAuditEntry>, DomainError>(
                    CatalogApplicationErrors.ProductNotFound());
            }
        }

        if (product is not null)
        {
            var access = await authorizer.RequireOwnerOrAdminAsync(query.Actor, product.OwnerId, cancellationToken);
            if (access.IsFailure)
            {
                return Result.Failure<IReadOnlyList<ProductAuditEntry>, DomainError>(access.Error);
            }
        }
        else
        {
            var admin = await authorizer.IsAdminAsync(query.Actor, cancellationToken);
            if (admin.IsFailure)
            {
                return Result.Failure<IReadOnlyList<ProductAuditEntry>, DomainError>(admin.Error);
            }

            if (!admin.Value)
            {
                return Result.Failure<IReadOnlyList<ProductAuditEntry>, DomainError>(
                    CatalogApplicationErrors.ProductAccessDenied());
            }
        }

        await using var auditUnit = await transactions.BeginAsync(cancellationToken: cancellationToken);
        var entries =
            await auditUnit.Audit.GetPageAsync(query.ProductId, query.Limit, query.BeforeId, cancellationToken);
        return Result.Success<IReadOnlyList<ProductAuditEntry>, DomainError>(entries);
    }
}
