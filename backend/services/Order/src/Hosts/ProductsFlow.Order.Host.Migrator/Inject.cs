using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;
using ProductsFlow.Order.Persistence.Postgres;
using ProductsFlow.Order.Sagas.Persistence;

namespace ProductsFlow.Order.Host.Migrator;

/// <summary>
/// Регистрирует зависимости консольного хоста миграций <c>ProductsFlow.Order.Host.Migrator</c>
/// (Kubernetes Pre-Deploy Job): основная БД PostgreSQL Order и схема саги <c>order_saga</c> без запуска брокера.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Подключает адаптер PostgreSQL Order, фабрику контекста <see cref="OrderSagaDbContext"/>
    /// и исполнитель идемпотентных миграций <see cref="OrderMigrationRunner"/>.
    /// </summary>
    /// <param name="services">Коллекция сервисов DI.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <param name="sectionName">Имя секции конфигурации мигратора.</param>
    /// <param name="configureOptions">Опциональное программное переопределение параметров миграции.</param>
    /// <returns>Та же коллекция сервисов для цепочки вызовов.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> или <paramref name="configuration"/> равен <c>null</c>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sectionName"/> пуст или состоит из пробелов.</exception>
    public static IServiceCollection AddOrderMigrator(
        this IServiceCollection services,
        IConfiguration configuration,
        string sectionName = OrderMigratorOptions.SectionName,
        Action<OrderMigratorOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        services.AddOrderPostgresPersistence(configuration);

        var optionsBuilder = services.AddOptions<OrderMigratorOptions>()
            .Bind(configuration.GetSection(sectionName))
            .ValidateDataAnnotations()
            .Validate(
                options => TryCreateConnectionStringBuilder(options.SagaConnectionString),
                "Некорректный формат строки подключения OrderMigrator:SagaConnectionString.")
            .ValidateOnStart();

        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
        }

        // Регистрируем OrderSagaDbContext напрямую, избегая AddOrderSagaPersistence -> OrderSagaTimeoutDispatcher (MassTransit IPublishEndpoint).
        services.AddDbContextFactory<OrderSagaDbContext>((provider, builder) =>
        {
            var options = provider.GetRequiredService<IOptionsMonitor<OrderMigratorOptions>>().CurrentValue;
            builder.UseNpgsql(
                options.SagaConnectionString,
                postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "order_saga"));
        });

        services.TryAddSingleton<OrderMigrationRunner>();
        return services;
    }

    private static bool TryCreateConnectionStringBuilder(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return false;
        }

        try
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString);
            return builder.Count > 0;
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException)
        {
            return false;
        }
    }
}
