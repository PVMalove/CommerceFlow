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
/// Читает авторитетную цену и применяет строгую доменную политику <see cref="CheckoutEligibilityPolicy"/> без обхода для владельца или администратора.
/// </summary>
/// <param name="transactions">Фабрика транзакций чтения Catalog.</param>
/// <param name="eligibilityPolicy">Доменная политика доступности товара для оформления.</param>
public sealed class GetCheckoutQuoteQueryHandler(
    ICatalogUnitOfWorkFactory transactions,
    CheckoutEligibilityPolicy eligibilityPolicy) : IQueryHandler<GetCheckoutQuoteQuery, CheckoutQuoteView>
{
    /// <inheritdoc />
    public async Task<Result<CheckoutQuoteView, DomainError>> Handle(
        GetCheckoutQuoteQuery query,
        CancellationToken cancellationToken)
    {
        if (query.Quantity <= 0)
        {
            return Result.Failure<CheckoutQuoteView, DomainError>(ProductErrors.InvalidQuantity());
        }

        var productId = ProductId.Create(query.ProductId);
        if (productId.IsFailure)
        {
            return Result.Failure<CheckoutQuoteView, DomainError>(CatalogApplicationErrors.CheckoutProductNotFound());
        }

        await using var unit = await transactions.BeginAsync(cancellationToken: cancellationToken);
        var product = await unit.Products.GetSnapshotAsync(productId.Value, cancellationToken);
        if (product is null)
        {
            return Result.Failure<CheckoutQuoteView, DomainError>(CatalogApplicationErrors.CheckoutProductNotFound());
        }

        var owner = await unit.Owners.GetAsync(product.OwnerId.Value, cancellationToken);
        var eligibility = eligibilityPolicy.Evaluate(product, owner?.IsActive == true);
        if (eligibility.IsFailure)
        {
            var mappedError = eligibility.Error.Code switch
            {
                "checkout_quote_hidden" => CatalogApplicationErrors.CheckoutProductHidden(),
                "checkout_quote_inactive" => CatalogApplicationErrors.CheckoutProductInactive(),
                _ => CatalogApplicationErrors.CheckoutProductNotFound()
            };
            return Result.Failure<CheckoutQuoteView, DomainError>(mappedError);
        }

        var amount = product.Price.ToKopecks();
        if (amount.IsFailure)
        {
            return Result.Failure<CheckoutQuoteView, DomainError>(CatalogApplicationErrors.InvalidCheckoutPrice());
        }

        return Result.Success<CheckoutQuoteView, DomainError>(
            new CheckoutQuoteView(product.Id.Value, product.Description, amount.Value, query.Quantity));
    }
}
