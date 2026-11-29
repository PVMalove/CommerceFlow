using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;
using ProductsFlow.Identity.Infrastructure;
using ProductsFlow.Identity.Infrastructure.Observability;
using ProductsFlow.Identity.Persistence.Postgres;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Messaging.RabbitMq;
using ProductsFlow.Observability.Core;
using ProductsFlow.Observability.Core.Maintenance;
using ProductsFlow.Persistence.Postgres.Outbox;
using RabbitMQ.Client;

namespace ProductsFlow.Identity.Host.OutboxWorker;

/// <summary>
/// Модульная регистрация изолированного хоста <c>ProductsFlow.Identity.Host.OutboxWorker</c>
/// (PostgreSQL Outbox → RabbitMQ + Catalog Barrier Confirmation Consumer, без Keycloak Admin REST и без ASP.NET Core).
/// </summary>
public static class Inject
{
    /// <summary>Регистрирует полный граф зависимостей <c>Host.OutboxWorker</c> из конфигурации.</summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddIdentityOutboxWorker(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddIdentityPostgresPersistence(configuration);
        services.AddIdentityOutboxWorkerCore(options =>
            configuration.GetSection(IdentityOutboxWorkerOptions.SectionName).Bind(options));
        services.AddOutboxRetentionCleanup(configuration);

        services.AddProductsFlowObservability(
            configuration,
            serviceName: "identity-outbox-worker",
            meterNames: [IdentityLifecycleTelemetry.MeterName],
            activitySourceNames:
            [
                IdentityLifecycleTelemetry.ActivitySourceName,
                "ProductsFlow.Messaging.RabbitMq",
                "ProductsFlow.Messaging.RabbitMq.Events"
            ]);

        return services;
    }

    /// <summary>Регистрирует воркер outbox и барьера Catalog с явной строкой подключения и программной настройкой RabbitMQ.</summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="connectionString">Строка подключения PostgreSQL Identity.</param>
    /// <param name="configure">Делегат настройки параметров RabbitMQ и барьера.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddIdentityOutboxWorker(
        this IServiceCollection services,
        string connectionString,
        Action<IdentityOutboxWorkerOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddIdentityPostgresPersistence(connectionString);
        return services.AddIdentityOutboxWorkerCore(configure);
    }

    private static IServiceCollection AddIdentityOutboxWorkerCore(
        this IServiceCollection services,
        Action<IdentityOutboxWorkerOptions> configure)
    {
        services.AddOptions<IdentityOutboxWorkerOptions>()
            .Configure(configure)
            .Validate(options => options.Address is { IsAbsoluteUri: true } uri
                                 && uri.Scheme is "amqp" or "amqps"
                                 && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
                                 && !string.IsNullOrWhiteSpace(options.Username)
                                 && !string.IsNullOrEmpty(options.Password),
                "Invalid Identity broker connection options.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.CatalogOwnerQueue)
                                 && Encoding.UTF8.GetByteCount(options.CatalogOwnerQueue) <= 255
                                 && options.PollInterval > TimeSpan.Zero
                                 && options.PollInterval <= TimeSpan.FromMinutes(1)
                                 && options.ReconnectDelay > TimeSpan.Zero
                                 && options.ReconnectDelay <= TimeSpan.FromMinutes(1)
                                 && options.BatchSize is >= 1 and <= 256,
                "Invalid Identity worker polling, reconnect, batch, or routing options.")
            .ValidateOnStart();

        services.TryAddSingleton(provider =>
            new OwnerBarrierProof(provider.GetRequiredService<IOptionsMonitor<IdentityOutboxWorkerOptions>>()
                .CurrentValue.DeactivationProofKey));
        services.TryAddSingleton<IConnectionFactory>(provider =>
        {
            var options = provider.GetRequiredService<IOptionsMonitor<IdentityOutboxWorkerOptions>>().CurrentValue;
            return new ConnectionFactory
            {
                Uri = options.Address!,
                UserName = options.Username,
                Password = options.Password,
                AutomaticRecoveryEnabled = false,
                RequestedConnectionTimeout = TimeSpan.FromSeconds(10),
                ContinuationTimeout = TimeSpan.FromSeconds(10)
            };
        });

        services.AddIdentityOutboxInfrastructure();
        services.AddRabbitMqEventConsumers().AddRabbitMqOutboxTransport();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IOutboxRetentionPruner, PostgresOutboxRetentionPruner>(provider =>
            new PostgresOutboxRetentionPruner(provider.GetRequiredService<NpgsqlDataSource>(), "identity.outbox_messages")));
        services.TryAddSingleton<IdentityDeactivationWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<IdentityDeactivationWorker>());
        return services;
    }
}
