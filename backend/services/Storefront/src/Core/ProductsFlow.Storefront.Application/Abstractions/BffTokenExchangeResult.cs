namespace ProductsFlow.Storefront.Application.Abstractions;

/// <summary>
/// Результат Keycloak Standard Token Exchange V2 для внутреннего сервиса.
/// </summary>
/// <param name="AccessToken">Делегированный токен доступа с узкой целевой аудиторией.</param>
/// <param name="ExpiresAtUtc">Время истечения делегированного токена в UTC.</param>
public sealed record BffTokenExchangeResult(string AccessToken, DateTimeOffset ExpiresAtUtc)
{
    /// <summary>
    /// Возвращает безопасное представление без значения токена.
    /// </summary>
    public override string ToString() => $"BffTokenExchangeResult {{ ExpiresAt = {ExpiresAtUtc:O} }}";
}
