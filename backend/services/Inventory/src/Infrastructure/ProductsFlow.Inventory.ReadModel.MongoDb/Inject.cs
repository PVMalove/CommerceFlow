using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProductsFlow.Inventory.Application.Abstractions;

namespace ProductsFlow.Inventory.ReadModel.MongoDb;

/// <summary>
/// Модульная регистрация документной Read-Model БД MongoDB микросервиса Inventory (<c>MongoDB.Driver 3.14.1</c>).
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует <see cref="InventoryMongoOptions"/> с валидацией на старте, метрики <see cref="InventoryMongoMetrics"/>,
    /// ленивое хранилище <see cref="MongoInventoryReadModelStore"/>, инициализатор индексов, readiness-пробу
    /// и узкие CQRS-порты <see cref="IInventoryReadModelReader"/> / <see cref="IInventoryReadModelProjector"/>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <param name="sectionName">Имя секции конфигурации MongoDB.</param>
    /// <param name="configureOptions">Опциональное программное переопределение параметров.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddInventoryMongoReadModel(
        this IServiceCollection services,
        IConfiguration configuration,
        string sectionName = InventoryMongoOptions.SectionName,
        Action<InventoryMongoOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        services.AddLogging();

        var optionsBuilder = services.AddOptions<InventoryMongoOptions>()
            .Bind(configuration.GetSection(sectionName))
            .ValidateDataAnnotations()
            .Validate(
                options => !string.IsNullOrWhiteSpace(options.ConnectionString),
                "InventoryMongo:ConnectionString must be configured.")
            .ValidateOnStart();

        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
        }

        services.TryAddSingleton<InventoryMongoMetrics>();
        services.TryAddSingleton<MongoInventoryReadModelStore>();
        services.TryAddSingleton<IInventoryReadModelStore>(sp => sp.GetRequiredService<MongoInventoryReadModelStore>());
        services.TryAddSingleton<IInventoryReadModelSchemaInitializer>(sp => sp.GetRequiredService<MongoInventoryReadModelStore>());
        services.TryAddSingleton<IInventoryMongoReadinessProbe>(sp => sp.GetRequiredService<MongoInventoryReadModelStore>());

        services.TryAddSingleton<InventoryReadModelStoreAdapter>();
        services.TryAddSingleton<IInventoryReadModelReader>(sp => sp.GetRequiredService<InventoryReadModelStoreAdapter>());
        services.TryAddSingleton<IInventoryReadModelProjector>(sp => sp.GetRequiredService<InventoryReadModelStoreAdapter>());
        return services;
    }
}
