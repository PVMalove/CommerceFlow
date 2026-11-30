using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Pagination;
using ProductsFlow.Kernel.Platform.Resilience;
using StackExchange.Redis;

namespace ProductsFlow.Catalog.Search;

/// <summary>
/// Регистрирует адаптер OpenSearch (с <see cref="SocketsHttpHandler"/>) и опциональный Redis-декоратор
/// кэша первой страницы поиска через <b>Scrutor</b> (<c>Decorate&lt;IProductSearchReader, CachedProductSearchReader&gt;</c>).
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует адаптер OpenSearch и Redis-кэш (через Scrutor) по секции конфигурации с валидацией на старте.
    /// </summary>
    /// <param name="services">Контейнер зависимостей приложения.</param>
    /// <param name="sectionName">Секция конфигурации поискового адаптера.</param>
    /// <param name="configureOptions">Опциональное программное переопределение параметров.</param>
    /// <param name="enableRedisCache">Подключать ли Scrutor-декоратор <see cref="CachedProductSearchReader"/>.</param>
    /// <returns>Та же коллекция сервисов для цепочки регистраций.</returns>
    public static IServiceCollection AddCatalogSearch(
        this IServiceCollection services,
        string sectionName = CatalogSearchOptions.SectionName,
        Action<CatalogSearchOptions>? configureOptions = null,
        bool enableRedisCache = true)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        services.AddLogging();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ISearchCursorCodec, SearchCursorCodec>();
        services.TryAddSingleton<CatalogSearchMetrics>();
        services.TryAddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IOptionsMonitor<CatalogSearchOptions>>().CurrentValue;
            return new SearchSingleFlightCoordinator(options.MaxConcurrentOpenSearchLoads);
        });

        var optionsBuilder = services.AddOptions<CatalogSearchOptions>()
            .BindConfiguration(sectionName)
            .ValidateDataAnnotations()
            .Validate(
                options => options.OpenSearchAddress is { IsAbsoluteUri: true }
                           && options.OpenSearchAddress.Scheme is "http" or "https",
                "OpenSearchAddress must be an absolute HTTP(S) URI.")
            .ValidateOnStart();
        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
        }

        var openSearchCircuitBreaker = new ProductsFlowCircuitBreaker("catalog-opensearch");

        services.AddHttpClient<OpenSearchProductSearch>((provider, client) =>
            {
                var options = provider.GetRequiredService<IOptionsMonitor<CatalogSearchOptions>>().CurrentValue;
                client.BaseAddress = options.OpenSearchAddress!;
                client.Timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds);
                client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                AllowAutoRedirect = false,
                UseCookies = false
            })
            .AddHttpMessageHandler(() => new ProductsFlowHttpResilienceHandler(
                openSearchCircuitBreaker,
                new ProductsFlowHttpResilienceOptions { MaxRetries = 2, RetryOnlyIdempotentMethods = true }));

        services.AddTransient<IProductSearchReader>(provider => provider.GetRequiredService<OpenSearchProductSearch>());
        services.AddTransient<IProductSearchIndexer>(provider =>
            provider.GetRequiredService<OpenSearchProductSearch>());
        services.AddTransient<IProductSearchReindexer>(provider =>
            provider.GetRequiredService<OpenSearchProductSearch>());

        if (enableRedisCache)
        {
            services.TryAddSingleton<IConnectionMultiplexer>(provider =>
            {
                var options = provider.GetRequiredService<IOptionsMonitor<CatalogSearchOptions>>().CurrentValue;
                if (string.IsNullOrWhiteSpace(options.RedisConnectionString))
                {
                    throw new InvalidOperationException(
                        "CatalogSearch:RedisConnectionString must be configured when Redis search cache is enabled.");
                }

                var config = ConfigurationOptions.Parse(options.RedisConnectionString);
                config.AbortOnConnectFail = false;
                return ConnectionMultiplexer.Connect(config);
            });
            services.TryAddSingleton<ISearchCacheStore, RedisSearchCacheStore>();
            services.Decorate<IProductSearchReader, CachedProductSearchReader>();
        }

        return services;
    }
}
