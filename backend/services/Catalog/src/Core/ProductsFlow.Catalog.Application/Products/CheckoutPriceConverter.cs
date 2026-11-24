using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.Application.Products;

/// <summary>
/// Переводит цену каталога из рублей в копейки, делегируя расчёт доменному <see cref="ProductPrice"/> (<c>ROUND_HALF_UP</c>).
/// </summary>
public sealed class CheckoutPriceConverter
{
    /// <summary>
    /// Округляет точное десятичное представление цены до целых копеек; половина копейки округляется вверх.
    /// </summary>
    /// <param name="rubles">Неотрицательная цена в рублях.</param>
    /// <returns>Количество копеек либо ошибка <c>INVALID_CHECKOUT_PRICE</c>.</returns>
    public Result<long, DomainError> ToKopecks(decimal rubles)
    {
        var price = ProductPrice.Create(rubles);
        if (price.IsFailure)
        {
            return Result.Failure<long, DomainError>(CatalogApplicationErrors.InvalidCheckoutPrice());
        }

        var kopecks = price.Value.ToKopecks();
        return kopecks.IsSuccess
            ? kopecks
            : Result.Failure<long, DomainError>(CatalogApplicationErrors.InvalidCheckoutPrice());
    }

    /// <summary>
    /// Преобразует конечное значение <see cref="double"/> (из legacy/внешних тестов) в целые копейки через <see cref="ProductPrice.FromDouble"/>.
    /// </summary>
    /// <param name="rubles">Неотрицательная конечная цена в рублях.</param>
    /// <returns>Количество копеек либо ошибка <c>INVALID_CHECKOUT_PRICE</c>.</returns>
    public Result<long, DomainError> ToKopecks(double rubles)
    {
        var price = ProductPrice.FromDouble(rubles);
        if (price.IsFailure)
        {
            return Result.Failure<long, DomainError>(CatalogApplicationErrors.InvalidCheckoutPrice());
        }

        var kopecks = price.Value.ToKopecks();
        return kopecks.IsSuccess
            ? kopecks
            : Result.Failure<long, DomainError>(CatalogApplicationErrors.InvalidCheckoutPrice());
    }
}
