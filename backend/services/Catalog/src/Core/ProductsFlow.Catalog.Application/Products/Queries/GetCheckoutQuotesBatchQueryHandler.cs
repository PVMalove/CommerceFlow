using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Catalog.Domain.Errors;
using ProductsFlow.Catalog.Domain.Services;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.Products.Queries;

/// <summary>
/// Пакетно читает авторитетные цены и владельцев одним батчем (<c>WHERE id IN (...)</c> и <c>WHERE user_id IN (...)</c>)
/// в единой транзакции чтения без N+1 и применяет строгую доменную политику <see cref="CheckoutEligibilityPolicy"/>.
/// </summary>
/// <param name="transactions">Фабрика транзакций чтения Catalog.</param>
/// <param name="eligibilityPolicy">Доменная политика доступности товара для оформления.</param>
public sealed class GetCheckoutQuotesBatchQueryHandler(
    ICatalogUnitOfWorkFactory transactions,
    CheckoutEligibilityPolicy eligibilityPolicy)
    : IQueryHandler<GetCheckoutQuotesBatchQuery, IReadOnlyList<CheckoutQuoteView>>
{
    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<CheckoutQuoteView>, DomainError>> Handle(
        GetCheckoutQuotesBatchQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Items is null || query.Items.Count is 0 or > 100)
        {
            return Result.Failure<IReadOnlyList<CheckoutQuoteView>, DomainError>(ProductErrors.InvalidQuantity());
        }

        var productIds = new ProductId[query.Items.Count];
        for (var index = 0; index < query.Items.Count; index++)
        {
            var item = query.Items[index];
            if (item.Quantity <= 0)
            {
                return Result.Failure<IReadOnlyList<CheckoutQuoteView>, DomainError>(ProductErrors.InvalidQuantity());
            }

            var productId = ProductId.Create(item.ProductId);
            if (productId.IsFailure)
            {
                return Result.Failure<IReadOnlyList<CheckoutQuoteView>, DomainError>(
                    CatalogApplicationErrors.CheckoutProductNotFound());
            }

            productIds[index] = productId.Value;
        }

        await using var unit = await transactions.BeginAsync(cancellationToken: cancellationToken);
        var productsById = await unit.Products.GetSnapshotsBatchAsync(productIds, cancellationToken);

        var ownerIds = new HashSet<Guid>(productsById.Count);
        foreach (var product in productsById.Values)
        {
            ownerIds.Add(product.OwnerId.Value);
        }

        var ownersById = ownerIds.Count > 0
            ? await unit.Owners.GetBatchAsync(ownerIds, cancellationToken)
            : new Dictionary<Guid, Domain.Specifications.OwnerSnapshot>();

        var quotes = new List<CheckoutQuoteView>(query.Items.Count);
        foreach (var item in query.Items)
        {
            if (!productsById.TryGetValue(item.ProductId, out var product))
            {
                return Result.Failure<IReadOnlyList<CheckoutQuoteView>, DomainError>(
                    CatalogApplicationErrors.CheckoutProductNotFound());
            }

            ownersById.TryGetValue(product.OwnerId.Value, out var owner);
            var eligibility = eligibilityPolicy.Evaluate(product, owner?.IsActive == true);
            if (eligibility.IsFailure)
            {
                var mappedError = eligibility.Error.Code switch
                {
                    "checkout_quote_hidden" => CatalogApplicationErrors.CheckoutProductHidden(),
                    "checkout_quote_inactive" => CatalogApplicationErrors.CheckoutProductInactive(),
                    _ => CatalogApplicationErrors.CheckoutProductNotFound()
                };
                return Result.Failure<IReadOnlyList<CheckoutQuoteView>, DomainError>(mappedError);
            }

            var amount = product.Price.ToKopecks();
            if (amount.IsFailure)
            {
                return Result.Failure<IReadOnlyList<CheckoutQuoteView>, DomainError>(
                    CatalogApplicationErrors.InvalidCheckoutPrice());
            }

            quotes.Add(new CheckoutQuoteView(product.Id.Value, product.Description, amount.Value, item.Quantity));
        }

        return Result.Success<IReadOnlyList<CheckoutQuoteView>, DomainError>(quotes);
    }
}
