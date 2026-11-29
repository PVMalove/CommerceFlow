using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Order.CatalogClient;

/// <summary>
/// Поставщик токена доступа для вызовов котировок Catalog из Order
/// (прямой проброс либо Keycloak Standard Token Exchange V2 на аудиторию <c>catalog-checkout</c>).
/// </summary>
public interface IOrderCatalogTokenProvider
{
    /// <summary>
    /// Возвращает токен доступа для вызова Catalog по входящему bearer-токену покупателя.
    /// </summary>
    /// <param name="incomingBearerToken">Исходный проверенный токен покупателя.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Делегированный (или исходный) токен доступа либо <c>CATALOG_UNAVAILABLE</c>.</returns>
    Task<Result<string, DomainError>> ResolveCatalogTokenAsync(
        string incomingBearerToken,
        CancellationToken cancellationToken = default);
}
