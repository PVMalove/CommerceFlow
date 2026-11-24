using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Catalog.Infrastructure;
using ProductsFlow.Catalog.Persistence.SqlServer;
using ProductsFlow.Catalog.ReadModel.Postgres;
using ProductsFlow.Catalog.Search;
using ProductsFlow.Catalog.Storage;

namespace ProductsFlow.Catalog.Host.Migrator;

/// <summary>
/// Регистрирует зависимости консольного хоста миграций и обслуживания Catalog (Kubernetes Pre-Deploy Job):
/// MS SQL Server Write DB, PostgreSQL Read-Model DB, bootstrap бакета MinIO S3 и zero-downtime реиндексация OpenSearch.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует целевые адаптеры миграции БД (MS SQL Server + PostgreSQL Read-Model).
    /// </summary>
    /// <param name="services">Коллекция сервисов DI.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddCatalogPolyglotMigrator(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddCatalogSqlServerPersistence()
            .AddCatalogReadModelPostgres();
        return services;
    }

    /// <summary>
    /// Регистрирует адаптер MinIO/S3 для однократного bootstrap-создания бакета из <c>Host.Migrator</c>.
    /// </summary>
    /// <param name="services">Коллекция сервисов DI.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddCatalogStorageBootstrapper(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddCatalogStorage();
        return services;
    }

    /// <summary>
    /// Регистрирует MS SQL Server и OpenSearch (без Redis) для zero-downtime переиндексации <c>--reindex-search</c>.
    /// </summary>
    /// <param name="services">Коллекция сервисов DI.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddCatalogSearchReindexMigrator(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddCatalogSqlServerPersistence()
            .AddCatalogSearch(enableRedisCache: false);
        return services;
    }

    /// <summary>
    /// Регистрирует переходную PostgreSQL-инфраструктуру для legacy-команд обслуживания.
    /// </summary>
    /// <param name="services">Коллекция сервисов DI.</param>
    /// <param name="connectionString">Строка подключения к переходной базе PostgreSQL.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddCatalogMigrator(
        this IServiceCollection services,
        string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddCatalogInfrastructure(connectionString);
        return services;
    }
}
