using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application.OwnerProjection;
using ProductsFlow.Catalog.Persistence.SqlServer;
using ProductsFlow.Catalog.Search;
using ProductsFlow.Messaging.RabbitMq;
using RabbitMQ.Client;

namespace ProductsFlow.Catalog.Host.SearchWorker;

/// <summary>
/// Регистрирует зависимости хоста индексации поиска Catalog (OpenSearch + локальное состояние владельцев в SQL Server + RabbitMQ).
/// </summary>
public static class Inject
{
    /// <summary>
    /// Подключает конфигурацию, адаптер OpenSearch (без Redis-кэша), хранилище владельцев и фоновый consumer <c>catalog.search-events</c>.
    /// </summary>
    /// <param name="services">Коллекция сервисов DI.</param>
    /// <param name="sectionName">Секция конфигурации воркера поиска.</param>
    /// <param name="configureOptions">Опциональное программное переопределение параметров воркера.</param>
    /// <returns>Та же коллекция сервисов для цепочки регистраций.</returns>
    public static IServiceCollection AddCatalogSearchWorker(
        this IServiceCollection services,
        string sectionName = CatalogSearchWorkerOptions.SectionName,
        Action<CatalogSearchWorkerOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        services.TryAddSingleton(TimeProvider.System);
        services.AddCatalogSearch(enableRedisCache: false);
        services.AddCatalogSqlServerPersistence();
        services.AddRabbitMqEventConsumers();

        // IOptionsMonitor<T> (Singleton): кэширует текущий объект и пересоздаёт его
        // только в момент реального изменения файла/секрета. Идеально для hot-reload без штрафа на каждый запрос.
        var optionsBuilder = services.AddOptions<CatalogSearchWorkerOptions>()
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

        services.TryAddSingleton<IdentityEventParser>();
        services.TryAddSingleton<CatalogSearchEventParser>();
        services.TryAddSingleton<CatalogSearchEventProcessor>();

        services.TryAddSingleton<IConnectionFactory>(provider =>
        {
            var options = provider.GetRequiredService<IOptionsMonitor<CatalogSearchWorkerOptions>>().CurrentValue;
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

        services.AddSingleton<CatalogSearchWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<CatalogSearchWorker>());
        return services;
    }
}
