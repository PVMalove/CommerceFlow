using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.ReadModel.Postgres.Caching;
using ProductsFlow.Catalog.ReadModel.Postgres.Routing;
using ProductsFlow.Catalog.ReadModel.Postgres.Schema;
using StackExchange.Redis;

namespace ProductsFlow.Catalog.ReadModel.Postgres;

/// <summary>
/// Регистрирует выделенную кросс-сервисную PostgreSQL Read-Model БД:
/// <see cref="CatalogReadModelDbContext"/> для версионирования DDL-схемы, <b>Dapper</b> поверх <see cref="ICatalogReadModelShardRouter"/>
/// (раздельные пулы primary / read-replica с контролем свежести и tenant-шардированием),
/// атомарные <c>ON CONFLICT</c> проекции и опциональный распределённый Redis-кэш карточек/первой страницы.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Подключает PostgreSQL Read-Model БД Catalog по секции конфигурации с валидацией параметров на старте.
    /// </summary>
    /// <param name="services">Контейнер зависимостей приложения.</param>
    /// <param name="sectionName">Секция конфигурации Read-Model БД.</param>
    /// <param name="configureOptions">Опциональное программное переопределение параметров.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddCatalogReadModelPostgres(
        this IServiceCollection services,
        string sectionName = CatalogReadModelPostgresOptions.SectionName,
        Action<CatalogReadModelPostgresOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        services.AddLogging();
        services.TryAddSingleton<CatalogReadModelMetrics>();

        var optionsBuilder = services.AddOptions<CatalogReadModelPostgresOptions>()
            .BindConfiguration(sectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
        }

        // Primary NpgsqlDataSource — долгоживущий Singleton для одношардовых миграций и readiness healthcheck.
        services.AddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IOptionsMonitor<CatalogReadModelPostgresOptions>>().CurrentValue;
            var csBuilder = new NpgsqlConnectionStringBuilder(options.ConnectionString);
            if (csBuilder.MaxPoolSize == 100 || csBuilder.MaxPoolSize > options.MaxPoolSize)
            {
                csBuilder.MaxPoolSize = options.MaxPoolSize;
            }

            return new NpgsqlDataSourceBuilder(csBuilder.ConnectionString).Build();
        });

        services.AddSingleton<ICatalogReadModelShardRouter>(provider =>
            new CatalogReadModelShardRouter(
                provider.GetRequiredService<IOptionsMonitor<CatalogReadModelPostgresOptions>>(),
                provider.GetRequiredService<CatalogReadModelMetrics>(),
                provider.GetRequiredService<ILogger<CatalogReadModelShardRouter>>(),
                provider.GetRequiredService<NpgsqlDataSource>()));

        services.AddHostedService<ReplicaFreshnessMonitorService>();

        // EF Core контекст переиспользует тот же NpgsqlDataSource для применения DDL-миграций в Host.Migrator.
        services.AddDbContextFactory<CatalogReadModelDbContext>((provider, dbOptions) =>
        {
            var dataSource = provider.GetRequiredService<NpgsqlDataSource>();
            var options = provider.GetRequiredService<IOptionsMonitor<CatalogReadModelPostgresOptions>>().CurrentValue;
            dbOptions.UseNpgsql(dataSource, npgsql =>
            {
                npgsql.CommandTimeout(options.CommandTimeoutSeconds);
                npgsql.MigrationsAssembly(typeof(CatalogReadModelDbContext).Assembly.FullName);
            });
        });

        services.AddSingleton<ICatalogProductCardReader, PostgresCatalogProductCardReader>();
        services.AddSingleton<ICatalogProductCardProjector, PostgresCatalogProductCardProjector>();

        return services;
    }

    /// <summary>
    /// Подключает Scrutor-декоратор <see cref="CachedCatalogProductCardReader"/> поверх <see cref="ICatalogProductCardReader"/>
    /// с отдельным бюджетом загрузок PostgreSQL и межрепличной арендой в Redis (активируется при <c>CatalogReadModelCache:Enabled=true</c>).
    /// </summary>
    /// <param name="services">Контейнер зависимостей приложения (должен уже содержать <see cref="IConnectionMultiplexer"/>).</param>
    /// <param name="sectionName">Секция конфигурации кэша Read-Model.</param>
    /// <param name="configureOptions">Опциональное программное переопределение параметров.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddCatalogReadModelRedisCache(
        this IServiceCollection services,
        string sectionName = CatalogReadModelCacheOptions.SectionName,
        Action<CatalogReadModelCacheOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        var optionsBuilder = services.AddOptions<CatalogReadModelCacheOptions>()
            .BindConfiguration(sectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
        }

        services.TryAddSingleton<IReadModelCacheStore, RedisReadModelCacheStore>();
        services.TryAddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IOptionsMonitor<CatalogReadModelCacheOptions>>().CurrentValue;
            return new ReadModelSingleFlightCoordinator(options.MaxConcurrentPostgresLoads);
        });
        services.Decorate<ICatalogProductCardReader, CachedCatalogProductCardReader>();
        return services;
    }
}
