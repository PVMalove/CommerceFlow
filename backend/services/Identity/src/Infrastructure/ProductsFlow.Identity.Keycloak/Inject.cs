using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Kernel.Platform.Resilience;

namespace ProductsFlow.Identity.Keycloak;

/// <summary>
/// Модульная регистрация клиента Keycloak Admin REST API для отзыва, реактивации и сверки профилей.
/// Поддерживает hot-reload секретов через <see cref="IOptionsMonitor{TOptions}"/> и защиту Circuit Breaker;
/// при небезопасной или неполной конфигурации переходит в режим fail-closed (<see cref="KeycloakRevocationFailure.AccessDenied"/>).
/// </summary>
public static class Inject
{
    /// <summary>Имя типизированного HTTP-клиента Keycloak Admin REST.</summary>
    public const string HttpClientName = "IdentityKeycloakAdmin";

    /// <summary>
    /// Регистрирует <see cref="KeycloakRevocationOptions"/> из конфигурации и реализации
    /// <see cref="IKeycloakAccountRevoker"/>, <see cref="IKeycloakAccountActivator"/> и <see cref="IKeycloakAccountInspector"/>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <param name="sectionName">Имя секции параметров Keycloak.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddIdentityKeycloakAdminClient(
        this IServiceCollection services,
        IConfiguration configuration,
        string sectionName = KeycloakRevocationOptions.SectionName)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        return services.AddIdentityKeycloakAdminClient(options => configuration.GetSection(sectionName).Bind(options));
    }

    /// <summary>
    /// Регистрирует клиент Keycloak Admin REST с программным конфигурированием <see cref="KeycloakRevocationOptions"/>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configure">Делегат настройки параметров Keycloak.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddIdentityKeycloakAdminClient(
        this IServiceCollection services,
        Action<KeycloakRevocationOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddOptions<KeycloakRevocationOptions>().Configure(configure);

        var keycloakCircuitBreaker = new ProductsFlowCircuitBreaker("identity-keycloak-admin");
        services.AddHttpClient(HttpClientName, client =>
            {
                client.Timeout = TimeSpan.FromSeconds(5);
                client.MaxResponseContentBufferSize = 128 * 1024;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2)
            })
            .AddHttpMessageHandler(() => new ProductsFlowHttpResilienceHandler(
                keycloakCircuitBreaker,
                new ProductsFlowHttpResilienceOptions { MaxRetries = 1, RetryOnlyIdempotentMethods = true }))
            .RemoveAllLoggers();

        // Регистрируем KeycloakAccountRevoker с IHttpClientFactory + IOptionsMonitor<KeycloakRevocationOptions>,
        // чтобы ротация RevocationClientSecret / Authority применялась в реальном времени без рестарта подов.
        services.TryAddSingleton<IKeycloakAccountRevoker>(provider => new KeycloakAccountRevoker(
            provider.GetRequiredService<IHttpClientFactory>(),
            provider.GetRequiredService<IOptionsMonitor<KeycloakRevocationOptions>>()));
        services.TryAddSingleton<IKeycloakAccountActivator>(provider =>
            (IKeycloakAccountActivator)provider.GetRequiredService<IKeycloakAccountRevoker>());
        services.TryAddSingleton<IKeycloakAccountInspector>(provider =>
            (IKeycloakAccountInspector)provider.GetRequiredService<IKeycloakAccountRevoker>());
        return services;
    }

    /// <summary>Проверяет, что строка является точным HTTPS URL вида <c>https://host/realms/{realm}</c> без query/fragment.</summary>
    /// <param name="value">Кандидат HTTPS authority realm.</param>
    /// <returns><c>true</c>, если authority валиден и безопасен; иначе <c>false</c>.</returns>
    public static bool IsRealmAuthority(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var authority)
            || authority.Scheme != Uri.UriSchemeHttps
            || authority.UserInfo.Length != 0
            || authority.Query.Length != 0
            || authority.Fragment.Length != 0
            || !string.Equals(authority.AbsoluteUri, value, StringComparison.Ordinal))
        {
            return false;
        }

        var realm = authority.AbsolutePath.LastIndexOf("/realms/", StringComparison.Ordinal);
        if (realm < 0)
        {
            return false;
        }

        var name = authority.AbsolutePath.AsSpan(realm + "/realms/".Length);
        return !name.IsEmpty && !name.Contains('/') && !name.Contains('%');
    }
}
