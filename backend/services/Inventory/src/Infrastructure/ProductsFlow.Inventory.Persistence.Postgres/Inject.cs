using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Persistence.Postgres.Outbox;

namespace ProductsFlow.Inventory.Persistence.Postgres;

/// <summary>
/// Модульная регистрация параметров подключения, <see cref="NpgsqlDataSource"/>,
/// фабрики outbox-транзакций (<see cref="IOutboxTransactionFactory"/>) и readiness-пробы PostgreSQL Write DB Inventory.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует <see cref="InventoryPostgresOptions"/> с валидацией на старте, пул подключений
    /// <see cref="NpgsqlDataSource"/>, <see cref="PostgresOutboxFactory"/> и <see cref="InventoryPostgresReadinessProbe"/>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <param name="sectionName">Имя секции параметров PostgreSQL.</param>
    /// <param name="configureOptions">Опциональное программное переопределение параметров.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddInventoryPostgresPersistence(
        this IServiceCollection services,
        IConfiguration configuration,
        string sectionName = InventoryPostgresOptions.SectionName,
        Action<InventoryPostgresOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        services.AddLogging();
        services.TryAddSingleton(TimeProvider.System);

        var optionsBuilder = services.AddOptions<InventoryPostgresOptions>()
            .Bind(configuration.GetSection(sectionName))
            .ValidateDataAnnotations()
            .Validate(
                options => !string.IsNullOrWhiteSpace(options.ConnectionString),
                "InventoryPostgres:ConnectionString must be configured.")
            .ValidateOnStart();

        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
        }

        services.TryAddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IOptionsMonitor<InventoryPostgresOptions>>().CurrentValue;
            return new NpgsqlDataSourceBuilder(options.BuildEffectiveConnectionString()).Build();
        });

        services.TryAddSingleton<IOutboxTransactionFactory, PostgresOutboxFactory>();
        services.TryAddSingleton<InventoryPostgresReadinessProbe>();
        return services;
    }
}
