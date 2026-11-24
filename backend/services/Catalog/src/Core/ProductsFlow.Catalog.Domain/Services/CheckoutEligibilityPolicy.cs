using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Domain.Errors;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.Domain.Services;

/// <summary>
/// Строгая доменная политика допустимости оформления заказа (checkout) без обхода для владельца и администратора.
/// Порядок проверок зафиксирован контрактом: удаление → неактивный владелец → неактивный товар.
/// </summary>
public sealed class CheckoutEligibilityPolicy
{
    /// <summary>
    /// Проверяет возможность оформления указанного товара с учётом активности его владельца.
    /// </summary>
    /// <param name="product">Агрегат товара.</param>
    /// <param name="ownerIsActive">Признак активности владельца товара.</param>
    /// <returns>Успех либо доменная ошибка (<c>product_deleted</c>, <c>checkout_quote_hidden</c>, <c>checkout_quote_inactive</c>).</returns>
    public UnitResult<DomainError> Evaluate(Product product, bool ownerIsActive)
    {
        ArgumentNullException.ThrowIfNull(product);

        if (product.IsDeleted)
        {
            return UnitResult.Failure(ProductErrors.Deleted());
        }

        if (!ownerIsActive)
        {
            return UnitResult.Failure(ProductErrors.CheckoutQuoteHidden());
        }

        if (!product.IsActive)
        {
            return UnitResult.Failure(ProductErrors.CheckoutQuoteInactive());
        }

        return UnitResult.Success<DomainError>();
    }

    /// <summary>
    /// Проверяет возможность оформления по неизменяемому снимку товара.
    /// </summary>
    /// <param name="state">Снимок состояния товара.</param>
    /// <param name="ownerIsActive">Признак активности владельца товара.</param>
    /// <returns>Успех либо доменная ошибка доступности.</returns>
    public UnitResult<DomainError> Evaluate(ProductState state, bool ownerIsActive)
    {
        ArgumentNullException.ThrowIfNull(state);

        if (state.IsDeleted)
        {
            return UnitResult.Failure(ProductErrors.Deleted());
        }

        if (!ownerIsActive)
        {
            return UnitResult.Failure(ProductErrors.CheckoutQuoteHidden());
        }

        if (!state.IsActive)
        {
            return UnitResult.Failure(ProductErrors.CheckoutQuoteInactive());
        }

        return UnitResult.Success<DomainError>();
    }
}
