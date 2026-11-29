using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ProductsFlow.Kernel.Platform.Resilience;
using ProductsFlow.Order.Application.Abstractions;

namespace ProductsFlow.Order.CatalogClient;

/// <summary>
/// Регистрирует типизированный HTTP-клиент Catalog для микросервиса Order
/// с <see cref="SocketsHttpHandler"/>, <see cref="IOptionsMonitor{TOptions}"/> и маскированием чувствительных заголовков.
/// </summary>
public static class Inject
{
    private static readonly string[] redactedHeaders = ["Authorization", "Cookie", "Set-Cookie"];

    /// <summary>
    /// Подключает HTTP-адаптер Catalog по секции конфигурации с валидацией на старте и доступом через <see cref="IOptionsMonitor{TOptions}"/>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей приложения.</param>
    /// <param name="configuration">Корневая конфигурация хоста для привязки секции Catalog.</param>
    /// <param name="sectionName">Имя секции конфигурации клиента Catalog.</param>
    /// <param name="configureOptions">Опциональное программное переопределение параметров клиента.</param>
    /// <returns>Построитель HTTP-клиента для дополнительной настройки транспорта.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> или <paramref name="configuration"/> равен <c>null</c>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sectionName"/> пуст или состоит из пробелов.</exception>
    public static IHttpClientBuilder AddOrderCatalogClient(
        this IServiceCollection services,
        IConfiguration configuration,
        string sectionName = OrderCatalogClientOptions.SectionName,
        Action<OrderCatalogClientOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        services.AddLogging();
        services.TryAddSingleton(TimeProvider.System);

        var optionsBuilder = services.AddOptions<OrderCatalogClientOptions>()
            .Bind(configuration.GetSection(sectionName))
            .ValidateDataAnnotations()
            .Validate(
                options => IsValidCatalogAddress(options.BaseAddress)
                           && (options.GrpcAddress is null || IsValidCatalogAddress(options.GrpcAddress)),
                "Catalog requires an absolute HTTP(S) address without credentials, query or fragment.")
            .ValidateOnStart();

        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
        }

        services.AddOptions<OrderCatalogTokenExchangeOptions>()
            .Bind(configuration.GetSection(OrderCatalogTokenExchangeOptions.SectionName))
            .PostConfigure(options =>
            {
                if (string.IsNullOrWhiteSpace(options.Authority))
                {
                    options.Authority = configuration["Keycloak:Authority"];
                }
            })
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddHttpClient(KeycloakOrderCatalogTokenProvider.HttpClientName)
            .RedactLoggedHeaders(redactedHeaders);
        services.AddSingleton<IOrderCatalogTokenProvider, KeycloakOrderCatalogTokenProvider>();

        services.AddSingleton<GrpcCheckoutQuoteProvider>();

        var catalogCircuitBreaker = new ProductsFlowCircuitBreaker("order-catalog");

        var builder = services.AddHttpClient<HttpCheckoutQuoteProvider>((serviceProvider, client) =>
            {
                var options = serviceProvider
                    .GetRequiredService<IOptionsMonitor<OrderCatalogClientOptions>>()
                    .CurrentValue;

                client.BaseAddress = options.BaseAddress!;
                client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
                client.MaxResponseContentBufferSize = options.MaxResponseContentBufferBytes;
                client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            })
            .ConfigurePrimaryHttpMessageHandler(serviceProvider =>
            {
                var options = serviceProvider
                    .GetRequiredService<IOptionsMonitor<OrderCatalogClientOptions>>()
                    .CurrentValue;

                return new SocketsHttpHandler
                {
                    PooledConnectionLifetime = TimeSpan.FromSeconds(options.PooledConnectionLifetimeSeconds),
                    AllowAutoRedirect = false,
                    UseCookies = false
                };
            })
            .AddHttpMessageHandler(() => new ProductsFlowHttpResilienceHandler(
                catalogCircuitBreaker,
                new ProductsFlowHttpResilienceOptions { MaxRetries = 2, RetryOnlyIdempotentMethods = true }))
            .RedactLoggedHeaders(redactedHeaders);

        services.AddTransient<ICheckoutQuoteProvider>(serviceProvider =>
        {
            var options = serviceProvider
                .GetRequiredService<IOptionsMonitor<OrderCatalogClientOptions>>()
                .CurrentValue;
            return options.GrpcAddress is not null
                ? serviceProvider.GetRequiredService<GrpcCheckoutQuoteProvider>()
                : serviceProvider.GetRequiredService<HttpCheckoutQuoteProvider>();
        });

        return builder;
    }

    /// <summary>
    /// Регистрирует типизированный клиент авторитетных цен Catalog без cookies, редиректов и автоматических повторов.
    /// </summary>
    /// <param name="services">Коллекция зависимостей Order.</param>
    /// <param name="baseAddress">Абсолютный HTTP(S)-адрес Catalog без учётных данных, query и fragment; путь API задаётся от корня сервера.</param>
    /// <param name="timeout">Общий таймаут заголовков и тела; <c>null</c> выбирает пять секунд.</param>
    /// <returns>Построитель клиента для дополнительной настройки транспорта.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> или <paramref name="baseAddress"/> равен <c>null</c>.</exception>
    /// <exception cref="ArgumentException"><paramref name="baseAddress"/> не является допустимым HTTP(S)-адресом.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> неположителен либо превышает диапазон <see cref="HttpClient.Timeout"/>.</exception>
    public static IHttpClientBuilder AddOrderCatalogClient(
        IServiceCollection services,
        Uri baseAddress,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(baseAddress);
        if (!IsValidCatalogAddress(baseAddress))
        {
            throw new ArgumentException(
                "Catalog requires an absolute HTTP(S) address without credentials, query or fragment.",
                nameof(baseAddress));
        }

        var requestTimeout = timeout ?? TimeSpan.FromSeconds(5);
        if (requestTimeout <= TimeSpan.Zero || requestTimeout.TotalMilliseconds > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "Catalog timeout must be positive and finite.");
        }

        services.AddLogging();
        services.TryAddSingleton(TimeProvider.System);

        return services.AddHttpClient<ICheckoutQuoteProvider, HttpCheckoutQuoteProvider>(client =>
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
            .RedactLoggedHeaders(redactedHeaders);
    }

    private static bool IsValidCatalogAddress(Uri? baseAddress)
    {
        return baseAddress is { IsAbsoluteUri: true }
               && baseAddress.Scheme is "http" or "https"
               && baseAddress.UserInfo.Length == 0
               && baseAddress.Query.Length == 0
               && baseAddress.Fragment.Length == 0;
    }
}
