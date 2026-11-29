using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Kernel.Platform.Resilience;

namespace ProductsFlow.Catalog.IdentityClient;

/// <summary>
/// Регистрирует типизированный HTTP-клиент Identity для микросервиса Catalog
/// с <see cref="SocketsHttpHandler"/>, <see cref="IOptionsMonitor{TOptions}"/>, метриками и маскированием секретов.
/// </summary>
public static class Inject
{
    private static readonly string[] RedactedHeaders = ["Authorization", "Cookie", "Set-Cookie"];

    /// <summary>
    /// Подключает HTTP-адаптер Identity по секции конфигурации с валидацией на старте и доступом через <see cref="IOptionsMonitor{TOptions}"/>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей приложения.</param>
    /// <param name="sectionName">Имя секции конфигурации Identity.</param>
    /// <param name="configureOptions">Опциональное программное переопределение параметров клиента.</param>
    /// <returns>Построитель HTTP-клиента для дополнительной настройки транспорта.</returns>
    public static IHttpClientBuilder AddCatalogIdentityClient(
        this IServiceCollection services,
        string sectionName = CatalogIdentityClientOptions.SectionName,
        Action<CatalogIdentityClientOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        services.AddLogging();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<CatalogIdentityClientMetrics>();
        services.TryAddSingleton<CatalogIdentityResolutionCache>(provider => new CatalogIdentityResolutionCache(
            provider.GetRequiredService<IOptionsMonitor<CatalogIdentityClientOptions>>(),
            provider.GetRequiredService<TimeProvider>()));

        // IOptionsMonitor<T> (Singleton): кэширует текущий объект и пересоздаёт его
        // только в момент реального изменения файла/секрета. Идеально для hot-reload без штрафа на каждый запрос.
        var optionsBuilder = services.AddOptions<CatalogIdentityClientOptions>()
            .BindConfiguration(sectionName)
            .ValidateDataAnnotations()
            .Validate(
                options => IsValidIdentityAddress(options.BaseAddress),
                "Identity requires an absolute HTTP(S) address without credentials, query or fragment.")
            .ValidateOnStart();

        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
        }

        var identityCircuitBreaker = new ProductsFlowCircuitBreaker("catalog-identity");

        return services.AddHttpClient<IIdentityGateway, HttpIdentityGateway>((serviceProvider, client) =>
            {
                var options = serviceProvider
                    .GetRequiredService<IOptionsMonitor<CatalogIdentityClientOptions>>()
                    .CurrentValue;

                client.BaseAddress = options.BaseAddress!;
                client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
                client.MaxResponseContentBufferSize = options.MaxResponseContentBufferBytes;
                client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            })
            .ConfigurePrimaryHttpMessageHandler(serviceProvider =>
            {
                var options = serviceProvider
                    .GetRequiredService<IOptionsMonitor<CatalogIdentityClientOptions>>()
                    .CurrentValue;

                return new SocketsHttpHandler
                {
                    PooledConnectionLifetime = TimeSpan.FromSeconds(options.PooledConnectionLifetimeSeconds),
                    AllowAutoRedirect = false,
                    UseCookies = false
                };
            })
            .AddHttpMessageHandler(() => new ProductsFlowHttpResilienceHandler(
                identityCircuitBreaker,
                new ProductsFlowHttpResilienceOptions { MaxRetries = 2, RetryOnlyIdempotentMethods = true }))
            .RedactLoggedHeaders(RedactedHeaders);
    }

    /// <summary>
    /// Подключает HTTP-адаптер Identity через типизированный клиент без автоматических редиректов и общих cookies.
    /// </summary>
    /// <param name="services">Контейнер зависимостей приложения.</param>
    /// <param name="baseAddress">Абсолютный HTTP(S)-адрес Identity без учётных данных, query и fragment; путь запроса фиксирован от корня сервера.</param>
    /// <param name="timeout">Общий таймаут заголовков и тела; <c>null</c> выбирает пять секунд.</param>
    /// <returns>Построитель HTTP-клиента для дополнительной настройки транспорта.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="baseAddress"/> равен <c>null</c>.</exception>
    /// <exception cref="ArgumentException"><paramref name="baseAddress"/> не является допустимым адресом Identity.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> неположителен либо превышает поддерживаемый диапазон <see cref="HttpClient.Timeout"/>.</exception>
    public static IHttpClientBuilder AddCatalogIdentityClient(
        this IServiceCollection services,
        Uri baseAddress,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(baseAddress);
        if (!IsValidIdentityAddress(baseAddress))
        {
            throw new ArgumentException(
                "Identity requires an absolute HTTP(S) address without credentials, query or fragment.",
                nameof(baseAddress));
        }

        var requestTimeout = timeout ?? TimeSpan.FromSeconds(5);
        if (requestTimeout <= TimeSpan.Zero || requestTimeout.TotalMilliseconds > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "Identity timeout must be positive and finite.");
        }

        services.AddLogging();
        services.TryAddSingleton<CatalogIdentityClientMetrics>();

        return services.AddHttpClient<IIdentityGateway, HttpIdentityGateway>(client =>
            {
                client.BaseAddress = baseAddress;
                client.Timeout = requestTimeout;
                client.MaxResponseContentBufferSize = 64 * 1024;
                client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                AllowAutoRedirect = false,
                UseCookies = false
            })
            .RedactLoggedHeaders(RedactedHeaders);
    }

    /// <summary>Подключает профиль с отдельной аудиторией и конфиденциальным клиентом Catalog.</summary>
    public static IServiceCollection AddCatalogIdentityTokenExchange(this IServiceCollection services,
        Action<KeycloakIdentityExchangeOptions> configure, bool allowLoopbackHttp = false)
    {
        services.AddOptions<KeycloakIdentityExchangeOptions>().Configure(configure)
            .Validate(options => options.Authority is { IsAbsoluteUri: true } uri && uri.UserInfo.Length == 0
                    && uri.Query.Length == 0 && uri.Fragment.Length == 0 && !uri.AbsolutePath.EndsWith('/')
                    && (uri.Scheme == "https" || (allowLoopbackHttp && uri.IsLoopback && uri.Scheme == "http"))
                    && !string.IsNullOrWhiteSpace(options.ClientId) && !string.IsNullOrWhiteSpace(options.ClientSecret)
                    && !string.IsNullOrWhiteSpace(options.Audience) && !string.IsNullOrWhiteSpace(options.Scope)
                    && !string.Equals(options.Audience, options.ClientId, StringComparison.Ordinal),
                "Keycloak token exchange requires the realm, Catalog client credentials and a separate profile audience.")
            .ValidateOnStart();

        services.AddOptions<CatalogIdentityClientOptions>()
            .Validate(options => options.BaseAddress is { } uri
                                 && (uri.Scheme == "https" ||
                                     (allowLoopbackHttp && uri.IsLoopback && uri.Scheme == "http")),
                "The Identity profile endpoint requires HTTPS in Keycloak mode.")
            .ValidateOnStart();

        var exchangeCircuitBreaker = new ProductsFlowCircuitBreaker("catalog-keycloak-exchange");
        services.AddHttpClient<KeycloakIdentityTokenExchange>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(3);
            client.MaxResponseContentBufferSize = 64 * 1024;
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        })
        .AddHttpMessageHandler(() => new ProductsFlowHttpResilienceHandler(
            exchangeCircuitBreaker,
            new ProductsFlowHttpResilienceOptions { MaxRetries = 0 }))
        .RedactLoggedHeaders(RedactedHeaders);

        return services;
    }

    private static bool IsValidIdentityAddress(Uri? baseAddress)
    {
        return baseAddress is { IsAbsoluteUri: true }
               && baseAddress.Scheme is "http" or "https"
               && baseAddress.UserInfo.Length == 0
               && baseAddress.Query.Length == 0
               && baseAddress.Fragment.Length == 0;
    }
}
