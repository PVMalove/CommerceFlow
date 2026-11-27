using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Order.Application.Abstractions;

/// <summary>
/// Позиция корзины для пакетного запроса авторитетных цен в каталоге.
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Quantity">Положительное количество единиц товара.</param>
public sealed record CheckoutQuoteItem(Guid ProductId, int Quantity);

/// <summary>
/// Получает авторитетную цену от каталога от имени покупателя.
/// </summary>
public interface ICheckoutQuoteProvider
{
    /// <summary>
    /// Возвращает цену единицы доступного для оформления товара; не доверяет цене из клиентского запроса.
    /// </summary>
    /// <param name="productId">Идентификатор товара серверной корзины.</param>
    /// <param name="quantity">Положительное количество единиц товара.</param>
    /// <param name="bearerToken">Токен покупателя, передаваемый в каталог; не журналируется.</param>
    /// <param name="cancellationToken">Токен отмены запроса к каталогу.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит цену единицы в копейках либо ошибку недоступности или отказа каталога.</returns>
    Task<Result<long, DomainError>> GetUnitPriceKopecksAsync(Guid productId, int quantity, string bearerToken,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Пакетно получает авторитетные цены для всех позиций корзины за один gRPC-вызов или ограниченный параллельный батч.
    /// </summary>
    /// <param name="items">Список позиций корзины с уникальными идентификаторами товаров.</param>
    /// <param name="bearerToken">Токен покупателя, передаваемый в каталог; не журналируется.</param>
    /// <param name="cancellationToken">Токен отмены запроса к каталогу.</param>
    /// <returns>Словарь авторитетных цен в копейках по <c>ProductId</c> либо ошибку каталога.</returns>
    async Task<Result<IReadOnlyDictionary<Guid, long>, DomainError>> GetUnitPricesKopecksAsync(
        IReadOnlyList<CheckoutQuoteItem> items,
        string bearerToken,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return Result.Success<IReadOnlyDictionary<Guid, long>, DomainError>(
                new Dictionary<Guid, long>(0));
        }

        if (items.Count == 1)
        {
            var single = items[0];
            var singleQuote = await GetUnitPriceKopecksAsync(
                single.ProductId, single.Quantity, bearerToken, cancellationToken);
            if (singleQuote.IsFailure)
            {
                return Result.Failure<IReadOnlyDictionary<Guid, long>, DomainError>(singleQuote.Error);
            }

            return Result.Success<IReadOnlyDictionary<Guid, long>, DomainError>(
                new Dictionary<Guid, long>(1) { [single.ProductId] = singleQuote.Value });
        }

        var prices = new Dictionary<Guid, long>(items.Count);
        foreach (var item in items)
        {
            var quote = await GetUnitPriceKopecksAsync(
                item.ProductId, item.Quantity, bearerToken, cancellationToken);
            if (quote.IsFailure)
            {
                return Result.Failure<IReadOnlyDictionary<Guid, long>, DomainError>(quote.Error);
            }

            prices[item.ProductId] = quote.Value;
        }

        return Result.Success<IReadOnlyDictionary<Guid, long>, DomainError>(prices);
    }
}
