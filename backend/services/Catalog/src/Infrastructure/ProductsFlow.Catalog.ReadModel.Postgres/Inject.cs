using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.ReadModel.Postgres.Schema;

namespace ProductsFlow.Catalog.ReadModel.Postgres;

/// <summary>
/// Регистрирует выделенную кросс-сервисную PostgreSQL Read-Model БД:
/// <see cref="CatalogReadModelDbContext"/> для версионирования DDL-схемы, <b>Dapper</b> поверх <see cref="NpgsqlDataSource"/> (<c>Singleton</c>)
/// для горячего чтения витрины и атомарные <c>ON CONFLICT</c> проекции без <c>ChangeTracker</c>.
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

        var optionsBuilder = services.AddOptions<CatalogReadModelPostgresOptions>()
            .BindConfiguration(sectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
        }

        // NpgsqlDataSource — долгоживущий Singleton, управляющий пулом соединений и кэшем prepared statements.
        services.AddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IOptionsMonitor<CatalogReadModelPostgresOptions>>().CurrentValue;
            return new NpgsqlDataSourceBuilder(options.ConnectionString).Build();
        });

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
}
