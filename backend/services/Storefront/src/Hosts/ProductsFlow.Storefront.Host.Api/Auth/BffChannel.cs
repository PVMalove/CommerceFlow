namespace ProductsFlow.Storefront.Host.Api.Auth;

/// <summary>
/// Публичный клиентский канал BFF (<c>Web</c> или <c>iOS</c>).
/// </summary>
public enum BffChannel
{
    /// <summary>Браузерный канал (<c>/api/web/v1</c>, cookie-сессия + CSRF/Origin).</summary>
    Web,

    /// <summary>Мобильный iOS-канал (<c>/api/ios/v1</c>, Bearer JWT).</summary>
    Ios
}
