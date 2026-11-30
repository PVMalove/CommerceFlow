using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Inventory.Application;
using ProductsFlow.Inventory.Application.Abstractions;
using ProductsFlow.Inventory.Application.Decorators;
using ProductsFlow.Inventory.Application.Projections;
using ProductsFlow.Inventory.Domain.Enums;
using ProductsFlow.Inventory.Messaging.Kafka;
using ProductsFlow.Inventory.ReadModel.MongoDb;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Messaging.Kafka.Configuration;
using ProductsFlow.Messaging.Kafka.Serialization;
using ProductsFlow.Observability.Core;

namespace ProductsFlow.Inventory.Host.ReadModelWorker;

/// <summary>
/// Параметры изолированного воркера проекций Apache Kafka → MongoDB Read-Model БД.
/// </summary>
public sealed class InventoryReadModelWorkerOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "InventoryReadModelWorker";

    /// <summary>
    /// Включает фоновый консьюмер событий <c>productsflow.inventory.events.v1</c>.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Таймаут вызова <c>Consume</c> в миллисекундах.
    /// </summary>
    [Range(100, 10_000)]
    public int ConsumeTimeoutMilliseconds { get; set; } = 500;
}

/// <summary>
/// Структурированные журналы <c>ProductsFlow.Inventory.Host.ReadModelWorker</c> через <c>[LoggerMessage]</c>.
/// </summary>
internal static partial class InventoryReadModelWorkerLog
{
    [LoggerMessage(EventId = 6701, Level = LogLevel.Information, Message = "Inventory ReadModel Kafka consumer subscribed to {Topic} (group={GroupId})")]
    internal static partial void Subscribed(ILogger logger, string topic, string groupId);

    [LoggerMessage(EventId = 6702, Level = LogLevel.Warning, Message = "Inventory ReadModel Kafka consume loop failed; retrying in 2s")]
    internal static partial void ConsumeLoopError(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 6703, Level = LogLevel.Information, Message = "Inventory ReadModel Kafka consumer closed cleanly")]
    internal static partial void Closed(ILogger logger);
}

/// <summary>
/// Маршрутизатор входящих событий <c>inventory.*.v1</c> из Apache Kafka в CQRS-проекторы MongoDB Read-Model БД.
/// </summary>
/// <param name="scopeFactory">Фабрика DI-областей для запуска CQRS-обработчиков.</param>
/// <param name="mongoMetrics">Опциональный сборщик метрик задержки проекции MongoDB.</param>
/// <param name="clock">Опциональный источник времени UTC для измерения задержки проекции.</param>
public sealed class InventoryReadModelKafkaEventHandler(
    IServiceScopeFactory scopeFactory,
    InventoryMongoMetrics? mongoMetrics = null,
    TimeProvider? clock = null) : IInventoryKafkaEventHandler
{
    private static readonly JsonDocumentOptions ParseOptions = new() { MaxDepth = 16 };
    private readonly TimeProvider timeProvider = clock ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task HandleAsync(KafkaEnvelope envelope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        using var doc = JsonDocument.Parse(envelope.PayloadJson, ParseOptions);
        var root = doc.RootElement;
        var version = ResolveProjectionVersion(root, envelope.OccurredAtUtc);

        await using var scope = scopeFactory.CreateAsyncScope();

        if (envelope.EventType == InventoryEventType.StockAdjusted.Name)
        {
            var productId = ParseRequiredGuid(root, "product_id");
            var quantityAfter = root.GetProperty("quantity_after").GetInt32();
            var reserved = ResolveReservedAfter(root);

            var handler = scope.ServiceProvider.GetRequiredService<ICommandHandler<ProjectInventoryStockCommand>>();
            var result = await handler.Handle(
                new ProjectInventoryStockCommand(productId, quantityAfter, reserved, version, envelope.OccurredAtUtc),
                cancellationToken);
            if (result.IsFailure)
            {
                throw new InventoryInvalidPayloadException(
                    result.Error.Code,
                    $"Stock projection validation failed: {result.Error.Code}");
            }

            mongoMetrics?.RecordProjectionLag("stock", (timeProvider.GetUtcNow() - envelope.OccurredAtUtc).TotalMilliseconds);
            return;
        }

        if (envelope.EventType is "inventory.reserved.v1" or "inventory.allocated.v1" or "inventory.released.v1")
        {
            var orderId = ParseRequiredGuid(root, "order_id");
            var status = envelope.EventType switch
            {
                "inventory.reserved.v1" => "active",
                "inventory.allocated.v1" => "allocated",
                _ => root.TryGetProperty("reason", out var reasonProp) && reasonProp.GetString() == "expired"
                    ? "expired"
                    : "released"
            };
            var expiresAt = root.TryGetProperty("expires_at", out var expProp) && expProp.ValueKind == JsonValueKind.String
                ? DateTimeOffset.Parse(expProp.GetString()!)
                : envelope.OccurredAtUtc;

            var lines = ParseLines(root);
            var handler = scope.ServiceProvider.GetRequiredService<ICommandHandler<ProjectInventoryReservationCommand>>();
            var result = await handler.Handle(
                new ProjectInventoryReservationCommand(orderId, status, expiresAt, lines, version, envelope.OccurredAtUtc),
                cancellationToken);
            if (result.IsFailure)
            {
                throw new InventoryInvalidPayloadException(
                    result.Error.Code,
                    $"Reservation projection validation failed: {result.Error.Code}");
            }

            mongoMetrics?.RecordProjectionLag("reservation", (timeProvider.GetUtcNow() - envelope.OccurredAtUtc).TotalMilliseconds);
        }
    }

    private static Guid ParseRequiredGuid(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var prop)
            || prop.ValueKind != JsonValueKind.String
            || !Guid.TryParse(prop.GetString(), out var value))
        {
            throw new InventoryInvalidPayloadException(
                $"invalid_{propertyName}",
                $"Required UUID field '{propertyName}' is missing or malformed.");
        }

        return value;
    }

    internal static long ResolveProjectionVersion(JsonElement root, DateTimeOffset occurredAtUtc)
    {
        // Приоритет 1: явная монотонная версия агрегата из PostgreSQL (не зависит от шарда и часов).
        if (root.TryGetProperty("projection_version", out var versionProp)
            && versionProp.ValueKind == JsonValueKind.Number
            && versionProp.TryGetInt64(out var explicitVersion)
            && explicitVersion > 0)
        {
            return explicitVersion;
        }

        // Приоритет 2 (legacy): outbox_id для обратной совместимости со старыми событиями.
        if (root.TryGetProperty("outbox_id", out var outboxProp)
            && outboxProp.ValueKind == JsonValueKind.Number
            && outboxProp.TryGetInt64(out var outboxId)
            && outboxId > 0)
        {
            return outboxId;
        }

        return occurredAtUtc.ToUnixTimeMilliseconds();
    }

    private static int ResolveReservedAfter(JsonElement root)
    {
        if (root.TryGetProperty("reserved_after", out var reservedAfterProp)
            && reservedAfterProp.ValueKind == JsonValueKind.Number)
        {
            return reservedAfterProp.GetInt32();
        }

        if (root.TryGetProperty("reserved", out var reservedProp)
            && reservedProp.ValueKind == JsonValueKind.Number)
        {
            return reservedProp.GetInt32();
        }

        return 0;
    }

    private static InventoryReservationLineReadView[] ParseLines(JsonElement root)
    {
        var result = new List<InventoryReservationLineReadView>();
        AppendLines(root, "confirmed_lines", "quantity", "confirmed", result);
        AppendLines(root, "allocated_lines", "quantity", "confirmed", result);
        AppendLines(root, "released_lines", "quantity", "confirmed", result);
        AppendLines(root, "unavailable_lines", "requested_quantity", "unavailable", result);
        return result.ToArray();
    }

    private static void AppendLines(
        JsonElement root,
        string propertyName,
        string quantityField,
        string status,
        List<InventoryReservationLineReadView> target)
    {
        if (!root.TryGetProperty(propertyName, out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var item in arr.EnumerateArray())
        {
            var productId = Guid.Parse(item.GetProperty("product_id").GetString()!);
            var qty = item.GetProperty(quantityField).GetInt32();
            target.Add(new InventoryReservationLineReadView(productId, qty, status));
        }
    }
}

/// <summary>
/// Фоновый консьюмер Apache Kafka → MongoDB Read-Model БД (<c>CooperativeSticky</c>, <c>ReadCommitted</c>,
/// ручной <c>StoreOffset</c>/<c>Commit</c> после успешного upsert или DLQ-изоляции и явный <c>consumer.Close()</c>).
/// </summary>
public sealed class InventoryReadModelWorkerService(
    InventoryKafkaEventProcessor processor,
    InventoryReadModelKafkaEventHandler eventHandler,
    IOptionsMonitor<InventoryKafkaOptions> kafkaOptionsMonitor,
    IOptionsMonitor<InventoryReadModelWorkerOptions> workerOptionsMonitor,
    ILogger<InventoryReadModelWorkerService> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!workerOptionsMonitor.CurrentValue.Enabled)
        {
            return;
        }

        var kafkaOptions = kafkaOptionsMonitor.CurrentValue;
        using var consumer = new ConsumerBuilder<string, byte[]>(
            KafkaConfigFactory.CreateConsumerConfig(kafkaOptions)).Build();

        consumer.Subscribe(kafkaOptions.InventoryEventsTopic);
        InventoryReadModelWorkerLog.Subscribed(logger, kafkaOptions.InventoryEventsTopic, kafkaOptions.ConsumerGroupId);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await ConsumeOneAsync(consumer, kafkaOptions.InventoryEventsTopic, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    InventoryReadModelWorkerLog.ConsumeLoopError(logger, exception);
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                }
            }
        }
        finally
        {
            consumer.Close();
            InventoryReadModelWorkerLog.Closed(logger);
        }
    }

    internal async Task<bool> ConsumeOneAsync(
        IConsumer<string, byte[]> consumer,
        string sourceTopic,
        CancellationToken cancellationToken)
    {
        var timeout = TimeSpan.FromMilliseconds(workerOptionsMonitor.CurrentValue.ConsumeTimeoutMilliseconds);
        var result = consumer.Consume(timeout);
        if (result is null || result.IsPartitionEOF)
        {
            return false;
        }

        var committed = await processor.ProcessAsync(sourceTopic, result.Message, eventHandler, cancellationToken);
        if (committed)
        {
            consumer.StoreOffset(result);
            consumer.Commit(result);
        }

        return committed;
    }
}

/// <summary>
/// Модульная регистрация изолированного хоста <c>ProductsFlow.Inventory.Host.ReadModelWorker</c>
/// (0 зависимостей от PostgreSQL Write DB, MassTransit, RabbitMQ и ASP.NET Core — чистый CQRS Read-Side Bulkhead).
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует граф зависимостей воркера проекций Kafka → MongoDB.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddInventoryReadModelWorker(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<InventoryReadModelWorkerOptions>()
            .Bind(configuration.GetSection(InventoryReadModelWorkerOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddInventoryMongoReadModel(configuration);
        services.AddInventoryReadModelProjections();
        services.AddInventoryKafkaMessaging(configuration);
        services.TryAddSingleton<InventoryReadModelKafkaEventHandler>();
        services.TryAddSingleton<InventoryReadModelWorkerService>();
        services.AddHostedService(provider => provider.GetRequiredService<InventoryReadModelWorkerService>());

        services.AddProductsFlowObservability(
            configuration,
            serviceName: "inventory-readmodel-worker",
            activitySourceNames: [InventoryKafkaDiagnostics.SourceName],
            meterNames:
            [
                InventoryApplicationMetrics.MeterName,
                InventoryKafkaDiagnostics.SourceName,
                InventoryMongoMetrics.MeterName
            ]);

        return services;
    }
}
