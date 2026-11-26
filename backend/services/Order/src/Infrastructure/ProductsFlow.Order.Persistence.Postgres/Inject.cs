using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Persistence.Postgres.Outbox;

namespace ProductsFlow.Order.Persistence.Postgres;

/// <summary>
/// Регистрирует целевой PostgreSQL-адаптер микросервиса Order
/// с <see cref="IOptionsMonitor{TOptions}"/>, <see cref="NpgsqlDataSource"/> и фабрикой outbox-транзакций.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Подключает параметры PostgreSQL, пул подключений и пробу готовности для сервиса Order.
    /// </summary>
    /// <param name="services">Контейнер зависимостей приложения.</param>
    /// <param name="configuration">Корневая конфигурация хоста для привязки секции PostgreSQL.</param>
    /// <param name="sectionName">Имя секции конфигурации PostgreSQL.</param>
    /// <param name="configureOptions">Опциональное программное переопределение параметров подключения.</param>
    /// <returns>Та же коллекция сервисов для продолжения регистрации.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> или <paramref name="configuration"/> равен <c>null</c>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sectionName"/> пуст или состоит из пробелов.</exception>
    public static IServiceCollection AddOrderPostgresPersistence(
        this IServiceCollection services,
        IConfiguration configuration,
        string sectionName = OrderPostgresOptions.SectionName,
        Action<OrderPostgresOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        services.AddLogging();
        services.TryAddSingleton(TimeProvider.System);

        var optionsBuilder = services.AddOptions<OrderPostgresOptions>()
            .Bind(configuration.GetSection(sectionName))
            .ValidateDataAnnotations()
            .Validate(
                options => TryCreateConnectionStringBuilder(options.ConnectionString, out _),
                "Некорректный формат строки подключения OrderPostgres:ConnectionString.")
            .ValidateOnStart();

        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
        }

        services.TryAddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IOptionsMonitor<OrderPostgresOptions>>().CurrentValue;
            var connectionStringBuilder = new NpgsqlConnectionStringBuilder(options.ConnectionString);
            if (!connectionStringBuilder.ShouldSerialize("Command Timeout"))
            {
                connectionStringBuilder.CommandTimeout = options.CommandTimeoutSeconds;
            }

            if (!connectionStringBuilder.ShouldSerialize("Maximum Pool Size"))
            {
                connectionStringBuilder.MaxPoolSize = options.MaxPoolSize;
            }

            if (!connectionStringBuilder.ShouldSerialize("Minimum Pool Size"))
            {
                connectionStringBuilder.MinPoolSize =
                    Math.Min(options.MinPoolSize, connectionStringBuilder.MaxPoolSize);
            }

            if (!connectionStringBuilder.ShouldSerialize("Connection Idle Lifetime"))
            {
                connectionStringBuilder.ConnectionIdleLifetime = options.ConnectionIdleLifetimeSeconds;
            }

            return new NpgsqlDataSourceBuilder(connectionStringBuilder.ConnectionString).Build();
        });

        services.TryAddSingleton<IOutboxTransactionFactory, PostgresOutboxFactory>();
        services.TryAddSingleton<IOrderPostgresReadinessProbe, NpgsqlOrderPostgresReadinessProbe>();
        return services;
    }

    private static bool TryCreateConnectionStringBuilder(
        string? connectionString,
        out NpgsqlConnectionStringBuilder builder)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            builder = new NpgsqlConnectionStringBuilder();
            return false;
        }

        try
        {
            builder = new NpgsqlConnectionStringBuilder(connectionString);
            return builder.Count > 0;
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException)
        {
            builder = new NpgsqlConnectionStringBuilder();
            return false;
        }
    }
}
