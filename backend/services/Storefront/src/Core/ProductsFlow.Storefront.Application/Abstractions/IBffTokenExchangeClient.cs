namespace ProductsFlow.Storefront.Application.Abstractions;

/// <summary>
/// Порт Keycloak Standard Token Exchange V2 с кэшированием и защитой Single-Flight.
/// </summary>
public interface IBffTokenExchangeClient
{
    /// <summary>
    /// Обменивает пользовательский токен доступа (<c>aud=productsflow-bff</c>) на делегированный токен
    /// для целевой аудитории (<c>order-api</c> или <c>identity-profile</c>).
    /// </summary>
    Task<BffOutcome<BffTokenExchangeResult>> ExchangeAsync(
        string subjectToken,
        string targetAudience,
        string targetScope,
        CancellationToken cancellationToken);
}
