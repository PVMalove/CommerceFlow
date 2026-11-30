using System.ComponentModel.DataAnnotations;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Inventory.Application;
using ProductsFlow.Inventory.Application.Decorators;
using ProductsFlow.Inventory.Application.Reservations.Expire;
using ProductsFlow.Inventory.Infrastructure;
using ProductsFlow.Inventory.Messaging.Kafka;
using ProductsFlow.Inventory.Persistence.Postgres;
using ProductsFlow.Inventory.Sagas;
using ProductsFlow.Inventory.Worker;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Observability.Core;

namespace ProductsFlow.Inventory.Host.SagaWorker;

/// <summary>
/// Параметры воркера команд саги Order и фонового TTL-освобождения резервов Inventory.
/// </summary>
public sealed class InventorySagaWorkerOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "InventorySagaWorker";

    /// <summary>
    /// Адрес брокера RabbitMQ для переходного контура MassTransit (<c>inventory-order-saga</c>).
    /// </summary>
    [Required]
    public string RabbitMqAddress { get; set; } = "amqp://localhost:5672/";

    /// <summary>
    /// Имя пользователя RabbitMQ.
    /// </summary>
    [Required]
    public string RabbitMqUsername { get; set; } = "guest";

    /// <summary>
    /// Пароль RabbitMQ (никогда не логируется).
    /// </summary>
    [Required]
    public string RabbitMqPassword { get; set; } = "guest";

    /// <summary>
    /// Включает фоновый опрос просроченных Active-резервов по TTL (<c>FOR UPDATE SKIP LOCKED</c>).
    /// </summary>
    public bool EnableTtlSweep { get; set; } = true;

    /// <summary>
    /// Интервал опроса просроченных резервов в секундах.
    /// </summary>
    [Range(1, 3600)]
    public int TtlSweepIntervalSeconds { get; set; } = 30;

    /// <summary>
    /// Максимальное число просроченных резервов за один цикл TTL-очистки.
    /// </summary>
    [Range(1, 500)]
    public int TtlSweepBatchLimit { get; set; } = 50;
}

/// <summary>
/// Структурированные журналы <c>ProductsFlow.Inventory.Host.SagaWorker</c> через <c>[LoggerMessage]</c>.
/// </summary>
internal static partial class InventorySagaWorkerLog
{
    [LoggerMessage(
        EventId = 6801,
        Level = LogLevel.Information,
        Message = "Inventory TTL sweep expired {ExpiredCount} reservations and released {ReleasedLinesCount} lines")]
    internal static partial void TtlSweepReleased(ILogger logger, int expiredCount, int releasedLinesCount);

    [LoggerMessage(
        EventId = 6802,
        Level = LogLevel.Warning,
        Message = "Inventory TTL sweep cycle failed; retrying after interval")]
    internal static partial void TtlSweepFailed(ILogger logger, Exception exception);
}

/// <summary>
/// Фоновый воркер освобождения просроченных активных резервов Inventory через CQRS-команду <see cref="ExpireReservationsCommand"/>.
/// </summary>
public sealed class InventoryReservationTtlSweepWorker(
    IServiceScopeFactory scopeFactory,
    IOptionsMonitor<InventorySagaWorkerOptions> optionsMonitor,
    TimeProvider clock,
    ILogger<InventoryReservationTtlSweepWorker> logger,
    InventorySagaMetrics? metrics = null) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var options = optionsMonitor.CurrentValue;
            try
            {
                if (options.EnableTtlSweep)
                {
                    await RunOnceAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                InventorySagaWorkerLog.TtlSweepFailed(logger, exception);
            }

            await Task.Delay(TimeSpan.FromSeconds(options.TtlSweepIntervalSeconds), clock, stoppingToken);
        }
    }

    internal async Task<ExpireReservationsResult> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        var batchLimit = optionsMonitor.CurrentValue.TtlSweepBatchLimit;
        await using var scope = scopeFactory.CreateAsyncScope();
        var handler = scope.ServiceProvider
            .GetRequiredService<ICommandHandler<ExpireReservationsCommand, ExpireReservationsResult>>();
        var result = await handler.Handle(new ExpireReservationsCommand(batchLimit), cancellationToken);
        if (result.IsFailure)
        {
            throw new InvalidOperationException($"TTL sweep command failed: {result.Error.Code}");
        }

        if (result.Value.ExpiredCount > 0)
        {
            metrics?.RecordTtlSweep(result.Value.ExpiredCount, result.Value.ReleasedLinesCount);
            InventorySagaWorkerLog.TtlSweepReleased(logger, result.Value.ExpiredCount, result.Value.ReleasedLinesCount);
        }

        return result.Value;
    }
}

/// <summary>
/// Модульная регистрация хоста <c>ProductsFlow.Inventory.Host.SagaWorker</c> (на базе <c>dotnet/runtime:10.0</c>).
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует граф зависимостей воркера саги Inventory: MassTransit consumer, PostgreSQL inbox,
    /// Write DB инфраструктуру, фоновый <see cref="InventoryReservationTtlSweepWorker"/> и <c>ProductsFlow.Observability.Core</c>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddInventorySagaWorker(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<InventorySagaWorkerOptions>()
            .Bind(configuration.GetSection(InventorySagaWorkerOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddInventoryPostgresPersistence(configuration);
        services.AddInventoryKafkaMessaging(configuration);
        services.AddInventoryUseCases(options =>
            configuration.GetSection("Inventory:Reservation").Bind(options));

        var connectionString = configuration["InventoryPostgres:ConnectionString"]
            ?? configuration.GetConnectionString("Inventory")
            ?? "Host=localhost;Database=productsflow_inventory;Username=postgres";

        services.AddInventoryInfrastructure(connectionString);
        services.AddInventorySagaInbox(connectionString);

        var workerOptions = new InventorySagaWorkerOptions();
        configuration.GetSection(InventorySagaWorkerOptions.SectionName).Bind(workerOptions);

        services.Configure<MassTransitHostOptions>(options =>
        {
            options.WaitUntilStarted = true;
            options.StartTimeout = TimeSpan.FromSeconds(30);
            options.StopTimeout = TimeSpan.FromSeconds(25);
        });

        services.AddMassTransit(registration =>
        {
            registration.AddInventoryOrderSagaConsumer();
            registration.UsingRabbitMq((context, bus) =>
            {
                bus.Host(new Uri(workerOptions.RabbitMqAddress), host =>
                {
                    host.Username(workerOptions.RabbitMqUsername);
                    host.Password(workerOptions.RabbitMqPassword);
                });
                bus.ConfigureEndpoints(context);
            });
        });

        services.TryAddSingleton<InventorySagaMetrics>();
        services.TryAddSingleton<InventoryReservationTtlSweepWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<InventoryReservationTtlSweepWorker>());

        services.AddProductsFlowObservability(
            configuration,
            serviceName: "inventory-saga-worker",
            activitySourceNames: [InventoryKafkaDiagnostics.SourceName],
            meterNames: [InventoryApplicationMetrics.MeterName, InventoryKafkaDiagnostics.SourceName, InventorySagaMetrics.MeterName]);

        return services;
    }
}
