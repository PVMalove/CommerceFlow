using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application;
using ProductsFlow.Catalog.ReadModel.Postgres;
using ProductsFlow.Messaging.RabbitMq;
using RabbitMQ.Client;

namespace ProductsFlow.Catalog.Host.ReadModelWorker;

/// <summary>
/// Регистрирует зависимости 6-го хоста Catalog (<c>Host.ReadModelWorker</c>):
/// выделенную PostgreSQL Read-Model БД, CQRS-проекторы 4 микросервисов и RabbitMQ-подписку <c>catalog.read-model-events</c>.
/// Полностью изолирован от MS SQL Server, OpenSearch, Redis, MinIO и HTTP-клиента Identity.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Подключает проекторы кросс-сервисной Read-Model БД и фоновый consumer RabbitMQ.
    /// </summary>
    /// <param name="services">Коллекция сервисов DI.</param>
    /// <param name="sectionName">Секция конфигурации воркера Read-Model.</param>
    /// <param name="configureOptions">Опциональное программное переопределение параметров воркера.</param>
    /// <returns>Та же коллекция сервисов для цепочки регистраций.</returns>
    public static IServiceCollection AddCatalogReadModelWorker(
        this IServiceCollection services,
        string sectionName = CatalogReadModelWorkerOptions.SectionName,
        Action<CatalogReadModelWorkerOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        services.TryAddSingleton(TimeProvider.System);
        services.AddCatalogReadModelProjections();
        services.AddCatalogReadModelPostgres();
        services.AddRabbitMqEventConsumers();

        // IOptionsMonitor<T> (Singleton): hot-reload конфигурации без штрафа на каждый запрос + ValidateOnStart.
        var optionsBuilder = services.AddOptions<CatalogReadModelWorkerOptions>()
            .BindConfiguration(sectionName)
            .ValidateDataAnnotations()
            .Validate(
                value => value.RabbitMqAddress is { IsAbsoluteUri: true } uri
                         && uri.Scheme is "amqp" or "amqps"
                         && uri.UserInfo.Length == 0
                         && uri.Query.Length == 0
                         && uri.Fragment.Length == 0,
                "An AMQP(S) broker address without credentials is required.")
            .Validate(
                value => !string.IsNullOrWhiteSpace(value.QueueName)
                         && Encoding.UTF8.GetByteCount(value.QueueName) <= 180
                         && value.RetryStages.Count > 0
                         && value.RetryStages.All(stage =>
                             !string.IsNullOrWhiteSpace(stage.Key)
                             && stage.Value > 0
                             && Encoding.UTF8.GetByteCount($"{value.QueueName}.{stage.Key}") <= 255),
                "A valid queue name and ordered positive retry stages are required.")
            .ValidateOnStart();

        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
        }

        services.TryAddSingleton<CatalogReadModelEventParser>();
        services.TryAddSingleton<CatalogReadModelEventProcessor>();

        services.TryAddSingleton<IConnectionFactory>(provider =>
        {
            var options = provider.GetRequiredService<IOptionsMonitor<CatalogReadModelWorkerOptions>>().CurrentValue;
            return new ConnectionFactory
            {
                Uri = options.RabbitMqAddress!,
                UserName = options.RabbitMqUsername,
                Password = options.RabbitMqPassword,
                AutomaticRecoveryEnabled = false,
                ConsumerDispatchConcurrency = 1,
                RequestedConnectionTimeout = TimeSpan.FromSeconds(10),
                ContinuationTimeout = TimeSpan.FromSeconds(10)
            };
        });

        services.AddSingleton<CatalogReadModelWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<CatalogReadModelWorker>());
        return services;
    }
}
