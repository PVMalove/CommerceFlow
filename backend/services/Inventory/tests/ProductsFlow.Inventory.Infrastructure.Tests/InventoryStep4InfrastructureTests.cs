using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Confluent.Kafka;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ProductsFlow.Inventory.Messaging.Kafka;
using ProductsFlow.Inventory.Persistence.Postgres;
using ProductsFlow.Inventory.ReadModel.MongoDb;
using ProductsFlow.Inventory.ReadModel.MongoDb.Documents;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Messaging.Kafka.Serialization;

namespace ProductsFlow.Inventory.Infrastructure.Tests;

/// <summary>
/// Модульные тесты Шага 4 (<c>Inventory.Infrastructure</c>):
/// MongoDB Read-Model BSON-модели и настройки клиента (<c>MongoDB.Driver 3.14.1</c>),
/// адаптер Apache Kafka поверх <c>ProductsFlow.Messaging.Kafka</c> (метрики, DLQ, Flush, Outbox)
/// и параметры пула PostgreSQL Write DB (без Docker).
/// </summary>
public sealed class InventoryStep4InfrastructureTests
{
    /// <summary>
    /// Проверяет, что <see cref="MongoInventoryReadModelStore.CreateClientSettings"/> задаёт
    /// явный пул соединений и таймауты MongoDB (Highload P2.3).
    /// </summary>
    [Fact]
    public void MongoClientSettingsApplyExplicitPoolAndTimeouts()
    {
        var defaults = MongoInventoryReadModelStore.CreateClientSettings(new InventoryMongoOptions
        {
            ConnectionString = "mongodb://localhost:27017"
        });
        Assert.Equal(100, defaults.MaxConnectionPoolSize);
        Assert.Equal(5, defaults.MinConnectionPoolSize);
        Assert.Equal(TimeSpan.FromSeconds(5), defaults.ConnectTimeout);
        Assert.Equal(TimeSpan.FromSeconds(15), defaults.SocketTimeout);

        var custom = MongoInventoryReadModelStore.CreateClientSettings(new InventoryMongoOptions
        {
            ConnectionString = "mongodb://localhost:27017",
            MaxConnectionPoolSize = 50,
            MinConnectionPoolSize = 10,
            ConnectTimeoutSeconds = 3,
            SocketTimeoutSeconds = 12
        });
        Assert.Equal(50, custom.MaxConnectionPoolSize);
        Assert.Equal(10, custom.MinConnectionPoolSize);
        Assert.Equal(TimeSpan.FromSeconds(3), custom.ConnectTimeout);
        Assert.Equal(TimeSpan.FromSeconds(12), custom.SocketTimeout);
    }

    /// <summary>
    /// Проверяет преобразование BSON-документов остатков и резервов MongoDB и настройки <see cref="MongoInventoryReadModelStore"/>.
    /// </summary>
    [Fact]
    public void MongoBsonDocumentsRoundTripAndClientSettingsPreserveTimeout()
    {
        var now = DateTimeOffset.Parse("2026-03-15T12:00:00Z");
        var productId = Guid.NewGuid();
        var stockDoc = new InventoryStockDocument(productId, 20, 5, 15, 3, now);
        var bsonStock = MongoInventoryStockDocument.From(stockDoc);
        Assert.Equal(productId.ToString("D"), bsonStock.ProductId);
        Assert.Equal(DateTimeKind.Utc, bsonStock.UpdatedAtUtc.Kind);
        var restoredStock = bsonStock.ToDocument();
        Assert.Equal(stockDoc, restoredStock);

        var orderId = Guid.NewGuid();
        var resDoc = new InventoryReservationDocument(
            orderId,
            "active",
            now.AddMinutes(15),
            [new InventoryReservationLineDocument(productId, 5, "confirmed")],
            2,
            now);
        var bsonRes = MongoInventoryReservationDocument.From(resDoc);
        var restoredRes = bsonRes.ToDocument();
        Assert.Equal(orderId, restoredRes.OrderId);
        Assert.Equal("active", restoredRes.Status);
        Assert.Equal(2, restoredRes.ProjectionVersion);
        var line = Assert.Single(restoredRes.Lines);
        Assert.Equal(productId, line.ProductId);
        Assert.Equal(5, line.RequestedQuantity);
        Assert.Equal("confirmed", line.Status);

        var settings = MongoInventoryReadModelStore.CreateClientSettings(new InventoryMongoOptions
        {
            ConnectionString = "mongodb://mongo-1:27017",
            ServerSelectionTimeoutSeconds = 7
        });
        Assert.Equal(TimeSpan.FromSeconds(7), settings.ServerSelectionTimeout);
    }

    /// <summary>
    /// Проверяет публикацию через <see cref="ConfluentInventoryEventProducer"/> (поверх <c>libs/ProductsFlow.Messaging.Kafka</c>),
    /// запись метрик <see cref="InventoryKafkaMetrics"/>, публикацию DLQ и вызов <c>Flush</c> при <c>Dispose</c>.
    /// </summary>
    /// <returns>Задача проверки продюсера Kafka.</returns>
    [Fact]
    public async Task KafkaProducerRoutesTopicsRecordsMetricsPublishesDlqAndFlushesOnDisposeAsync()
    {
        var fakeProducer = new FakeConfluentProducer();
        using var metrics = new InventoryKafkaMetrics();
        var optionsMonitor = new StaticOptionsMonitor<InventoryKafkaOptions>(new InventoryKafkaOptions
        {
            BootstrapServers = "kafka:9092"
        });

        var producedOutcomes = new ConcurrentBag<string>();
        var dlqCount = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == InventoryKafkaDiagnostics.SourceName)
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
        {
            if (instrument.Name == "inventory.kafka.produced")
            {
                foreach (var tag in tags)
                {
                    if (tag.Key == "outcome") producedOutcomes.Add(tag.Value?.ToString() ?? string.Empty);
                }
            }
            else if (instrument.Name == "inventory.kafka.dlq_routed")
            {
                Interlocked.Increment(ref dlqCount);
            }
        });
        listener.Start();

        var productId = Guid.NewGuid();
        var envelope = new KafkaEnvelope(
            Guid.NewGuid(),
            "inventory.adjusted.v1",
            InventoryKafkaTopics.FormatPartitionKey(productId),
            "{\"delta\":5}",
            DateTimeOffset.Parse("2026-03-15T12:00:00Z"),
            "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01");

        using (var producer = new ConfluentInventoryEventProducer(
                   fakeProducer, optionsMonitor, metrics, NullLogger<ConfluentInventoryEventProducer>.Instance))
        {
            await producer.PublishEventAsync(envelope);
            await producer.PublishDeadLetterAsync(
                InventoryKafkaTopics.InventoryEvents,
                productId.ToString("D"),
                "corrupt"u8.ToArray(),
                "invalid_event_id_header");
        }

        Assert.True(fakeProducer.Flushed);
        Assert.Equal(2, fakeProducer.Published.Count);
        Assert.Equal(InventoryKafkaTopics.InventoryEvents, fakeProducer.Published[0].Topic);
        Assert.Equal(productId.ToString("D"), fakeProducer.Published[0].Message.Key);
        Assert.Equal("productsflow.inventory.events.v1.dlq.v1", fakeProducer.Published[1].Topic);
        Assert.Contains("success", producedOutcomes);
        Assert.True(dlqCount >= 1);
    }

    /// <summary>
    /// Проверяет детерминированный <c>EventId</c> и возврат <c>false</c> в <see cref="InventoryKafkaOutboxTransport"/> при ошибке брокера.
    /// </summary>
    /// <returns>Задача проверки Outbox-транспорта.</returns>
    [Fact]
    public async Task KafkaOutboxTransportIsDeterministicAndHandlesTransientProduceExceptionAsync()
    {
        var fakeProducer = new FakeConfluentProducer { ThrowOnProduce = true };
        using var metrics = new InventoryKafkaMetrics();
        var optionsMonitor = new StaticOptionsMonitor<InventoryKafkaOptions>(new InventoryKafkaOptions
        {
            BootstrapServers = "kafka:9092"
        });
        using var eventProducer = new ConfluentInventoryEventProducer(
            fakeProducer, optionsMonitor, metrics, NullLogger<ConfluentInventoryEventProducer>.Instance);
        var transport = new InventoryKafkaOutboxTransport(eventProducer);

        var outboxMessage = new OutboxMessage(
            42L,
            "Inventory",
            Guid.NewGuid(),
            "inventory.adjusted.v1",
            new Dictionary<string, object?> { ["delta"] = 5 },
            DateTimeOffset.Parse("2026-03-15T12:00:00Z"),
            null,
            0,
            null,
            null);

        var deliveredOnError = await transport.PublishAsync(outboxMessage, CancellationToken.None);
        Assert.False(deliveredOnError);

        fakeProducer.ThrowOnProduce = false;
        var delivered = await transport.PublishAsync(outboxMessage, CancellationToken.None);
        Assert.True(delivered);
        var publishedMessage = Assert.Single(fakeProducer.Published).Message;
        var eventId1 = KafkaHeaders.TryGet(publishedMessage.Headers, KafkaHeaders.EventId);
        Assert.True(await transport.PublishAsync(outboxMessage, CancellationToken.None));
        var eventId2 = KafkaHeaders.TryGet(fakeProducer.Published[1].Message.Headers, KafkaHeaders.EventId);
        Assert.Equal(eventId1, eventId2);
    }

    /// <summary>
    /// Проверяет <see cref="InventoryKafkaEventProcessor"/>: изоляция poison-pill в DLQ и доставка валидного события в обработчик.
    /// </summary>
    /// <returns>Задача проверки DLQ-процессора.</returns>
    [Fact]
    public async Task KafkaEventProcessorRoutesPoisonPillToDlqAndHandlesValidMessageAsync()
    {
        var fakeProducer = new FakeConfluentProducer();
        using var metrics = new InventoryKafkaMetrics();
        var optionsMonitor = new StaticOptionsMonitor<InventoryKafkaOptions>(new InventoryKafkaOptions
        {
            BootstrapServers = "kafka:9092"
        });
        using var eventProducer = new ConfluentInventoryEventProducer(
            fakeProducer, optionsMonitor, metrics, NullLogger<ConfluentInventoryEventProducer>.Instance);

        var processor = new InventoryKafkaEventProcessor(eventProducer, metrics);
        var handler = new RecordingEventHandler();

        // 1. Poison-pill без обязательных заголовков -> DLQ + возврат true для коммита offset.
        var poisonCommitted = await processor.ProcessAsync(
            InventoryKafkaTopics.InventoryEvents,
            new Message<string, byte[]> { Key = "bad", Value = "{}"u8.ToArray() },
            handler);
        Assert.True(poisonCommitted);
        Assert.Empty(handler.Handled);
        Assert.Single(fakeProducer.Published, p => p.Topic == "productsflow.inventory.events.v1.dlq.v1");

        // 2. Валидное событие -> передаётся в handler.
        var validEnvelope = new KafkaEnvelope(
            Guid.NewGuid(),
            "inventory.adjusted.v1",
            Guid.NewGuid().ToString("D"),
            "{\"quantity_after\":10}",
            DateTimeOffset.Parse("2026-03-15T12:00:00Z"));
        var validMessage = KafkaMessageCodec.Encode(validEnvelope);

        var validCommitted = await processor.ProcessAsync(
            InventoryKafkaTopics.InventoryEvents,
            validMessage,
            handler);
        Assert.True(validCommitted);
        var handled = Assert.Single(handler.Handled);
        Assert.Equal(validEnvelope.EventId, handled.EventId);
    }

    /// <summary>
    /// Проверяет настройку пула соединений в <see cref="InventoryPostgresOptions"/>.
    /// </summary>
    [Fact]
    public void PostgresOptionsBuildEffectiveConnectionStringWithPoolTuning()
    {
        var options = new InventoryPostgresOptions
        {
            ConnectionString = "Host=localhost;Database=inventory;Username=postgres",
            CommandTimeoutSeconds = 45,
            MaxPoolSize = 120,
            MinPoolSize = 10
        };

        var effective = options.BuildEffectiveConnectionString();
        Assert.Contains("Timeout=45", effective, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Maximum Pool Size=120", effective, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Minimum Pool Size=10", effective, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class RecordingEventHandler : IInventoryKafkaEventHandler
    {
        public List<KafkaEnvelope> Handled { get; } = [];

        public Task HandleAsync(KafkaEnvelope envelope, CancellationToken cancellationToken = default)
        {
            Handled.Add(envelope);
            return Task.CompletedTask;
        }
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class FakeConfluentProducer : IProducer<string, byte[]>
    {
        public List<(string Topic, Message<string, byte[]> Message)> Published { get; } = [];
        public bool Flushed { get; private set; }
        public bool ThrowOnProduce { get; set; }

        public Handle Handle => throw new NotSupportedException();
        public string Name => "fake-inventory-producer";

        public Task<DeliveryResult<string, byte[]>> ProduceAsync(
            string topic,
            Message<string, byte[]> message,
            CancellationToken cancellationToken = default)
        {
            if (ThrowOnProduce)
            {
                throw new ProduceException<string, byte[]>(
                    new Error(ErrorCode.Local_MsgTimedOut, "Broker timeout"),
                    new DeliveryResult<string, byte[]> { Topic = topic, Message = message });
            }

            Published.Add((topic, message));
            return Task.FromResult(new DeliveryResult<string, byte[]>
            {
                Topic = topic,
                Partition = new Partition(0),
                Offset = new Offset(Published.Count),
                Message = message
            });
        }

        public Task<DeliveryResult<string, byte[]>> ProduceAsync(
            TopicPartition topicPartition,
            Message<string, byte[]> message,
            CancellationToken cancellationToken = default) =>
            ProduceAsync(topicPartition.Topic, message, cancellationToken);

        public void Produce(string topic, Message<string, byte[]> message, Action<DeliveryReport<string, byte[]>>? deliveryHandler = null) =>
            throw new NotSupportedException();

        public void Produce(TopicPartition topicPartition, Message<string, byte[]> message, Action<DeliveryReport<string, byte[]>>? deliveryHandler = null) =>
            throw new NotSupportedException();

        public int Poll(TimeSpan timeout) => 0;

        public int Flush(TimeSpan timeout)
        {
            Flushed = true;
            return 0;
        }

        public void Flush(CancellationToken cancellationToken = default) => Flushed = true;
        public void InitTransactions(TimeSpan timeout) { }
        public void BeginTransaction() { }
        public void CommitTransaction(TimeSpan timeout) { }
        public void CommitTransaction() { }
        public void AbortTransaction(TimeSpan timeout) { }
        public void AbortTransaction() { }
        public void SendOffsetsToTransaction(IEnumerable<TopicPartitionOffset> offsets, IConsumerGroupMetadata groupMetadata, TimeSpan timeout) { }
        public int AddBrokers(string brokers) => 0;
        public void SetSaslCredentials(string username, string password) { }
        public void Dispose() { }
    }
}
