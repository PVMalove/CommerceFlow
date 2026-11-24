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
            .Validate(value => !value.UseKeycloak || IsKeycloakConfiguration(value),
                "Keycloak requires an exact HTTPS realm issuer and an API audience.")
            .Validate(value => value.CacheLifetime > TimeSpan.Zero && value.UnknownKeyRefreshInterval > TimeSpan.Zero
                                                                   && value.FailureBackoff > TimeSpan.Zero &&
                                                                   value.RequestTimeout > TimeSpan.Zero
                                                                   && value.RequestTimeout.TotalMilliseconds <=
                                                                   int.MaxValue,
                "Identity refresh intervals and timeout must be positive and finite.")
            .ValidateOnStart();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<JwksAccessTokenVerifier>();
        services.AddSingleton<IAccessTokenVerifier>(provider => provider.GetRequiredService<JwksAccessTokenVerifier>());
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

    /// <summary>Подключает общий локальный валидатор JWT к одному доверенному realm Keycloak.</summary>
    public static IServiceCollection AddKeycloakTokenVerification(this IServiceCollection services,
        string authority, string audience, bool allowLoopbackHttp = false)
    {
        return services.AddIdentityTokenVerification(options =>
        {
            options.UseKeycloak = true;
            options.BaseAddress = Uri.TryCreate(authority, UriKind.Absolute, out var uri) ? uri : null;
            options.Issuer = authority;
            options.Audience = audience;
            options.AllowLoopbackHttp = allowLoopbackHttp;
        });
    }

    private static bool IsKeycloakConfiguration(IdentityTokenOptions value) =>
        value.Audience is { Length: > 0 }
        && value.BaseAddress is { } uri
        && uri.AbsolutePath.Contains("/realms/", StringComparison.Ordinal)
        && !uri.AbsolutePath.EndsWith('/')
        && (uri.Scheme == Uri.UriSchemeHttps || (value.AllowLoopbackHttp && uri.IsLoopback))
        && string.Equals(uri.AbsoluteUri, value.Issuer, StringComparison.Ordinal);
}
