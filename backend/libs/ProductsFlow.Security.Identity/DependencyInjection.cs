using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ProductsFlow.Security.Identity.Abstractions;
using ProductsFlow.Security.Identity.Configuration;
using ProductsFlow.Security.Identity.Tokens;

namespace ProductsFlow.Security.Identity;

/// <summary>
/// Регистрирует проверку токенов и ограниченный HTTP-клиент JWKS в DI.
/// </summary>
public static class DependencyInjection
{
    /// <summary>
    /// Подключает общий кэш публичных ключей и проверку RS256-токенов Identity.
    /// </summary>
    /// <param name="services">Контейнер зависимостей приложения.</param>
    /// <param name="configure">Настройка доверенного сервера, издателя и интервалов обновления.</param>
    /// <returns>Та же коллекция для дальнейшей регистрации сервисов.</returns>
    public static IServiceCollection AddIdentityTokenVerification(this IServiceCollection services,
        Action<IdentityTokenOptions> configure)
    {
        services.AddOptions<IdentityTokenOptions>().Configure(configure)
            .Validate(value => value.BaseAddress is { IsAbsoluteUri: true } uri && uri.Scheme is "http" or "https"
                    && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0,
                "A trusted HTTP(S) Identity address is required.")
            .Validate(
                value => !string.IsNullOrWhiteSpace(value.Issuer) &&
                         (value.Audience is null || !string.IsNullOrWhiteSpace(value.Audience)),
                "Issuer and configured audience must not be empty.")
            .Validate(value => value.CacheLifetime > TimeSpan.Zero && value.UnknownKeyRefreshInterval > TimeSpan.Zero
                                                                   && value.FailureBackoff > TimeSpan.Zero &&
                                                                   value.RequestTimeout > TimeSpan.Zero
                                                                   && value.RequestTimeout.TotalMilliseconds <=
                                                                   int.MaxValue,
                "Identity refresh intervals and timeout must be positive and finite.")
            .ValidateOnStart();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IAccessTokenVerifier, JwksAccessTokenVerifier>();
        services.AddHttpClient("IdentityJwks", (provider, client) =>
        {
            var configuration = provider.GetRequiredService<IOptions<IdentityTokenOptions>>().Value;
            client.BaseAddress = configuration.BaseAddress;
            client.Timeout = configuration.RequestTimeout;
            client.MaxResponseContentBufferSize = 256 * 1024;
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            { AllowAutoRedirect = false, UseCookies = false });
        return services;
    }
}
