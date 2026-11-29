using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Domain.UnitOfWork;

namespace ProductsFlow.Order.Application.Checkout;

/// <summary>
/// Рассчитывает предварительную сумму корзины вне транзакции БД через пакетный вызов Catalog,
/// сверяя <c>cart_version</c> до и после получения цен.
/// </summary>
/// <param name="unitOfWorkFactory">Фабрика коротких чтений корзины.</param>
/// <param name="catalog">Источник авторитетных цен Catalog.</param>
public sealed class GetCheckoutQuoteQueryHandler(
    ICheckoutUnitOfWorkFactory unitOfWorkFactory,
    ICheckoutQuoteProvider catalog)
    : IQueryHandler<GetCheckoutQuoteQuery, CheckoutQuoteView>
{
    private const string CurrencyRub = "RUB";

    /// <inheritdoc />
    public async Task<Result<CheckoutQuoteView, DomainError>> Handle(
        GetCheckoutQuoteQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.Actor is null
            || query.Actor.Id == Guid.Empty
            || query.CartVersion == Guid.Empty
            || string.IsNullOrWhiteSpace(query.BearerToken))
        {
            return Result.Failure<CheckoutQuoteView, DomainError>(CheckoutErrors.InvalidCheckoutRequest());
        }

        IReadOnlyList<CheckoutQuoteItem> snapshotItems;
        await using (var readUnit = await unitOfWorkFactory.BeginAsync(cancellationToken))
        {
            var cart = await readUnit.Carts.GetForUserAsync(query.Actor.Id, cancellationToken);
            if (cart is null || cart.Version != query.CartVersion)
            {
                return Result.Failure<CheckoutQuoteView, DomainError>(CheckoutErrors.CartVersionConflict());
            }

            if (cart.Lines.Count == 0)
            {
                return Result.Failure<CheckoutQuoteView, DomainError>(CheckoutErrors.EmptyCart());
            }

            if (cart.HasLockedLines)
            {
                return Result.Failure<CheckoutQuoteView, DomainError>(CheckoutErrors.LineLocked());
            }

            var items = new CheckoutQuoteItem[cart.Lines.Count];
            for (var index = 0; index < cart.Lines.Count; index++)
            {
                var line = cart.Lines[index];
                items[index] = new CheckoutQuoteItem(line.ProductId.Value, line.Quantity.Value);
            }

            snapshotItems = items;
        }

        var quotesResult = await catalog.GetUnitPricesKopecksAsync(
            snapshotItems,
            query.BearerToken,
            cancellationToken);
        if (quotesResult.IsFailure)
        {
            return Result.Failure<CheckoutQuoteView, DomainError>(quotesResult.Error);
        }

        var quotes = quotesResult.Value;
        long totalKopecks = 0;
        foreach (var item in snapshotItems)
        {
            if (!quotes.TryGetValue(item.ProductId, out var unitPriceKopecks)
                || unitPriceKopecks is <= 0 or > int.MaxValue)
            {
                return Result.Failure<CheckoutQuoteView, DomainError>(CheckoutErrors.InvalidCheckoutQuote());
            }

            try
            {
                checked
                {
                    totalKopecks += (long)unitPriceKopecks * item.Quantity;
                }
            }
            catch (OverflowException)
            {
                return Result.Failure<CheckoutQuoteView, DomainError>(CheckoutErrors.InvalidCheckoutQuote());
            }
        }

        await using (var verifyUnit = await unitOfWorkFactory.BeginAsync(cancellationToken))
        {
            var currentCart = await verifyUnit.Carts.GetForUserAsync(query.Actor.Id, cancellationToken);
            if (currentCart is null || currentCart.Version != query.CartVersion)
            {
                return Result.Failure<CheckoutQuoteView, DomainError>(CheckoutErrors.CartVersionConflict());
            }
        }

        return Result.Success<CheckoutQuoteView, DomainError>(
            new CheckoutQuoteView(query.CartVersion, totalKopecks, CurrencyRub));
    }
}
