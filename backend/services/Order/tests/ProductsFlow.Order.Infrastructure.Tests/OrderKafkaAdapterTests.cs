using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text;
using Confluent.Kafka;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Order.Messaging.Kafka;
using ProductsFlow.Order.Persistence.Postgres;

namespace ProductsFlow.Order.Infrastructure.Tests;

/// <summary>
/// Модульные проверки адаптера Apache Kafka (<c>Confluent.Kafka</c>), транспорта <see cref="OrderKafkaOutboxTransport"/>,
/// DLQ-процессора <see cref="OrderKafkaReplyProcessor"/> и параметров пула <see cref="OrderPostgresOptions"/> (без Docker).
/// </summary>
public sealed class OrderKafkaAdapterTests
{
    /// <summary>
    /// Проверяет продакшен-настройки продюсера и консьюмера Kafka (<c>Acks.All</c>, <c>EnableIdempotence</c>,
    /// <c>Lz4</c>, <c>EnableAutoCommit = false</c>, <c>CooperativeSticky</c>, <c>ReadCommitted</c>).
    /// </summary>
    [Fact]
    public void ConfigFactoryProducesReliableProducerAndConsumerConfigurations()
    {
        var options = new OrderKafkaOptions
        {
            BootstrapServers = "kafka-1:9092,kafka-2:9092",
            ClientId = "order-test-client",
            ConsumerGroupId = "order-test-group",
            LingerMs = 10,
            BatchSizeBytes = 131_072,
            MaxInFlightRequestsPerConnection = 5
        };

        var producerConfig = OrderKafkaConfigFactory.CreateProducerConfig(options);
        Assert.Equal("kafka-1:9092,kafka-2:9092", producerConfig.BootstrapServers);
        Assert.Equal(Acks.All, producerConfig.Acks);
        Assert.True(producerConfig.EnableIdempotence);
        Assert.Equal(5, producerConfig.MaxInFlight);
        Assert.Equal(CompressionType.Lz4, producerConfig.CompressionType);
        Assert.Equal(10, producerConfig.LingerMs);
        Assert.Equal(131_072, producerConfig.BatchSize);
        Assert.True(producerConfig.SocketKeepaliveEnable);

        var consumerConfig = OrderKafkaConfigFactory.CreateConsumerConfig(options);
        Assert.Equal("order-test-group", consumerConfig.GroupId);
        Assert.Equal(AutoOffsetReset.Earliest, consumerConfig.AutoOffsetReset);
        Assert.False(consumerConfig.EnableAutoCommit);
        Assert.False(consumerConfig.EnableAutoOffsetStore);
        Assert.Equal(PartitionAssignmentStrategy.CooperativeSticky, consumerConfig.PartitionAssignmentStrategy);
        Assert.Equal(IsolationLevel.ReadCommitted, consumerConfig.IsolationLevel);
    }

    /// <summary>
    /// Проверяет маршрутизацию топиков, ключи партиционирования, DLQ-имена и цикл Encode/Decode кодека Kafka.
    /// </summary>
    [Fact]
    public void TopicsAndCodecRoundTripHeadersPartitionKeyAndRejectCorruptMessages()
    {
        var options = new OrderKafkaOptions { BootstrapServers = "kafka:9092" };
        Assert.Equal(OrderKafkaTopics.OrderEvents, OrderKafkaTopics.ResolveTopic("order.completed.v1", options));
        Assert.Equal(OrderKafkaTopics.SagaCommands, OrderKafkaTopics.ResolveTopic("inventory.reserve.v1", options));
        Assert.Equal(OrderKafkaTopics.SagaCommands, OrderKafkaTopics.ResolveTopic("payment.capture.v1", options));
        Assert.Equal("productsflow.order.saga.replies.v1.dlq.v1",
            OrderKafkaTopics.DeadLetterTopic(OrderKafkaTopics.SagaReplies));
        Assert.Throws<ArgumentException>(() => OrderKafkaTopics.FormatOrderPartitionKey(Guid.Empty));

        var orderId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var occurredAt = DateTimeOffset.Parse("2026-03-15T12:00:00Z");
        var envelope = new OrderKafkaEnvelope(
            eventId,
            "order.completed.v1",
            orderId,
            "{\"order_id\":\"test\"}",
            occurredAt,
            "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01");

        var encoded = OrderKafkaMessageCodec.Encode(envelope);
        Assert.Equal(orderId.ToString("D"), encoded.Key);
        Assert.Equal("order.completed.v1",
            OrderKafkaMessageCodec.TryGetHeader(encoded.Headers, OrderKafkaMessageCodec.EventTypeHeader));
        Assert.Equal(eventId.ToString("D"),
            OrderKafkaMessageCodec.TryGetHeader(encoded.Headers, OrderKafkaMessageCodec.EventIdHeader));
        Assert.Equal("1",
            OrderKafkaMessageCodec.TryGetHeader(encoded.Headers, OrderKafkaMessageCodec.SchemaVersionHeader));
        Assert.Equal("application/json",
            OrderKafkaMessageCodec.TryGetHeader(encoded.Headers, OrderKafkaMessageCodec.ContentTypeHeader));

        Assert.True(OrderKafkaMessageCodec.TryDecode(encoded, out var decoded, out var error));
        Assert.Null(error);
        Assert.NotNull(decoded);
        Assert.Equal(eventId, decoded.EventId);
        Assert.Equal(orderId, decoded.OrderId);
        Assert.Equal("order.completed.v1", decoded.EventType);
        Assert.Equal("{\"order_id\":\"test\"}", decoded.PayloadJson);
        Assert.Equal(envelope.TraceContext, decoded.TraceContext);

        // Повреждённое сообщение без обязательных заголовков не бросает исключение, а возвращает причину для DLQ.
        Assert.False(OrderKafkaMessageCodec.TryDecode(
            new Message<string, byte[]> { Key = "k", Value = "{}"u8.ToArray() }, out _, out var missingHeader));
        Assert.Equal("invalid_event_id_header", missingHeader);
    }

    /// <summary>
    /// Проверяет публикацию через <see cref="ConfluentOrderEventProducer"/>: выбор топика, запись метрик,
    /// OpenTelemetry-спан, отправку в DLQ и вызов <c>Flush</c> при <c>Dispose</c>.
    /// </summary>
    /// <returns>Задача проверки продюсера Kafka.</returns>
    [Fact]
    public async Task ConfluentProducerRoutesTopicsRecordsTelemetryPublishesDlqAndFlushesOnDisposeAsync()
    {
        var fakeProducer = new FakeConfluentProducer();
        using var metrics = new OrderKafkaMetrics();
        var optionsMonitor = new StaticOptionsMonitor<OrderKafkaOptions>(new OrderKafkaOptions
        {
            BootstrapServers = "kafka:9092"
        });

        var recordedProduced = new ConcurrentBag<(string Topic, string Outcome)>();
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == OrderKafkaDiagnostics.SourceName && instrument.Name == "order.kafka.produced")
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            var dict = tags.ToArray().ToDictionary(pair => pair.Key, pair => pair.Value?.ToString() ?? string.Empty);
            recordedProduced.Add((dict["topic"], dict["outcome"]));
        });
        meterListener.Start();

        var activities = new ConcurrentBag<Activity>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == OrderKafkaDiagnostics.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => activities.Add(activity)
        };
        ActivitySource.AddActivityListener(activityListener);

        var producer = new ConfluentOrderEventProducer(
            fakeProducer,
            optionsMonitor,
            metrics,
            NullLogger<ConfluentOrderEventProducer>.Instance);

        var orderId = Guid.NewGuid();
        var envelope = new OrderKafkaEnvelope(
            Guid.NewGuid(),
            "order.completed.v1",
            orderId,
            "{\"total\":100}",
            DateTimeOffset.Parse("2026-03-15T12:00:00Z"));

        await producer.PublishAsync(envelope);

        var sent = Assert.Single(fakeProducer.SentMessages);
        Assert.Equal(OrderKafkaTopics.OrderEvents, sent.Topic);
        Assert.Equal(orderId.ToString("D"), sent.Message.Key);
        Assert.Contains((OrderKafkaTopics.OrderEvents, "success"), recordedProduced);
        var span = Assert.Single(activities);
        Assert.Equal("kafka", span.GetTagItem("messaging.system"));

        await producer.PublishDeadLetterAsync(
            OrderKafkaTopics.SagaReplies,
            orderId.ToString("D"),
            "corrupt"u8.ToArray(),
            "invalid_event_id_header");

        Assert.Equal(2, fakeProducer.SentMessages.Count);
        var dlq = fakeProducer.SentMessages[1];
        Assert.Equal("productsflow.order.saga.replies.v1.dlq.v1", dlq.Topic);
        Assert.Equal("invalid_event_id_header",
            OrderKafkaMessageCodec.TryGetHeader(dlq.Message.Headers, OrderKafkaMessageCodec.DeadLetterReasonHeader));

        producer.Dispose();
        Assert.True(fakeProducer.Flushed);
        Assert.True(fakeProducer.Disposed);
    }

    /// <summary>
    /// Проверяет детерминированный <c>EventId</c> и возврат <c>false</c> при брокерской ошибке <see cref="ProduceException{TKey, TValue}"/>
    /// в <see cref="OrderKafkaOutboxTransport"/>.
    /// </summary>
    /// <returns>Задача проверки outbox-транспорта Kafka.</returns>
    [Fact]
    public async Task OutboxTransportUsesDeterministicEventIdAndReturnsFalseOnBrokerFailureAsync()
    {
        var fakeProducer = new FakeConfluentProducer();
        using var metrics = new OrderKafkaMetrics();
        using var producer = new ConfluentOrderEventProducer(
            fakeProducer,
            new StaticOptionsMonitor<OrderKafkaOptions>(new OrderKafkaOptions { BootstrapServers = "kafka:9092" }),
            metrics,
            NullLogger<ConfluentOrderEventProducer>.Instance);
        var transport = new OrderKafkaOutboxTransport(producer);

        var outboxMessage = new OutboxMessage(
            Id: 42,
            AggregateType: "Order",
            AggregateId: Guid.NewGuid(),
            EventType: "order.completed.v1",
            Payload: new Dictionary<string, object?> { ["total_amount"] = 99.50m },
            OccurredAt: DateTimeOffset.Parse("2026-03-15T12:00:00Z"));

        var id1 = OrderKafkaOutboxTransport.CreateDeterministicEventId(outboxMessage);
        var id2 = OrderKafkaOutboxTransport.CreateDeterministicEventId(outboxMessage);
        Assert.Equal(id1, id2);
        Assert.NotEqual(Guid.Empty, id1);

        Assert.True(await transport.PublishAsync(outboxMessage, CancellationToken.None));

        fakeProducer.FailNextProduce = true;
        Assert.False(await transport.PublishAsync(outboxMessage, CancellationToken.None));
    }

    /// <summary>
    /// Проверяет процессор ответов саги <see cref="OrderKafkaReplyProcessor"/>: валидное сообщение вызывает обработчик,
    /// а poison-pill уходит в DLQ и позволяет зафиксировать offset без блокировки партиции.
    /// </summary>
    /// <returns>Задача проверки процессора ответов саги Kafka.</returns>
    [Fact]
    public async Task ReplyProcessorDispatchesValidMessagesAndRoutesPoisonPillsToDlqAsync()
    {
        var fakeProducer = new FakeConfluentProducer();
        using var metrics = new OrderKafkaMetrics();
        using var producer = new ConfluentOrderEventProducer(
            fakeProducer,
            new StaticOptionsMonitor<OrderKafkaOptions>(new OrderKafkaOptions { BootstrapServers = "kafka:9092" }),
            metrics,
            NullLogger<ConfluentOrderEventProducer>.Instance);
        var processor = new OrderKafkaReplyProcessor(producer, metrics);
        var handler = new RecordingReplyHandler();

        var validEnvelope = new OrderKafkaEnvelope(
            Guid.NewGuid(),
            "inventory.reserved.v1",
            Guid.NewGuid(),
            "{\"confirmed\":[]}",
            DateTimeOffset.Parse("2026-03-15T12:00:00Z"));
        var encoded = OrderKafkaMessageCodec.Encode(validEnvelope);

        Assert.True(await processor.ProcessAsync(OrderKafkaTopics.SagaReplies, encoded, handler));
        Assert.Single(handler.Handled);

        // Poison-pill: пустые заголовки и битый payload -> отправка в DLQ и возврат true для коммита offset.
        var poison = new Message<string, byte[]>
        {
            Key = "broken-key",
            Value = Encoding.UTF8.GetBytes("not-json")
        };
        Assert.True(await processor.ProcessAsync(OrderKafkaTopics.SagaReplies, poison, handler));
        Assert.Single(handler.Handled);
        var dlq = Assert.Single(fakeProducer.SentMessages);
        Assert.Equal("productsflow.order.saga.replies.v1.dlq.v1", dlq.Topic);
    }

    /// <summary>
    /// Проверяет валидацию параметров пула и строки подключения <see cref="OrderPostgresOptions"/> на старте DI.
    /// </summary>
    [Fact]
    public void PostgresOptionsValidateConnectionStringAndPoolLimitsOnStart()
    {
        var validConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OrderPostgres:ConnectionString"] =
                    "Host=localhost;Port=5432;Database=orders;Username=order_app;Password=secret",
                ["OrderPostgres:MaxPoolSize"] = "40",
                ["OrderPostgres:MinPoolSize"] = "4",
                ["OrderPostgres:ConnectionIdleLifetimeSeconds"] = "120"
            })
            .Build();

        using var provider = new ServiceCollection()
            .AddOrderPostgresPersistence(validConfig)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });

        var opts = provider.GetRequiredService<IOptionsMonitor<OrderPostgresOptions>>().CurrentValue;
        Assert.Equal(40, opts.MaxPoolSize);
        Assert.Equal(4, opts.MinPoolSize);
        Assert.Equal(120, opts.ConnectionIdleLifetimeSeconds);
    }

    private sealed class RecordingReplyHandler : IOrderKafkaReplyHandler
    {
        public List<OrderKafkaEnvelope> Handled
        {
            get;
        } = [];

        public Task HandleAsync(OrderKafkaEnvelope envelope, CancellationToken cancellationToken = default)
        {
            Handled.Add(envelope);
            return Task.CompletedTask;
        }
    }

    private sealed class StaticOptionsMonitor<T>(T currentValue) : IOptionsMonitor<T>
    {
        public T CurrentValue => currentValue;
        public T Get(string? name) => currentValue;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class FakeConfluentProducer : IProducer<string, byte[]>
    {
        public List<(string Topic, Message<string, byte[]> Message)> SentMessages
        {
            get;
        } = [];

        public bool FailNextProduce
        {
            get;
            set;
        }

        public bool Flushed
        {
            get;
            private set;
        }

        public bool Disposed
        {
            get;
            private set;
        }

        public Handle Handle => throw new NotSupportedException();
        public string Name => "fake-kafka-producer";

        public Task<DeliveryResult<string, byte[]>> ProduceAsync(
            string topic,
            Message<string, byte[]> message,
            CancellationToken cancellationToken = default)
        {
            if (FailNextProduce)
            {
                FailNextProduce = false;
                throw new ProduceException<string, byte[]>(
                    new Error(ErrorCode.Local_MsgTimedOut, "Simulated broker timeout"),
                    new DeliveryResult<string, byte[]> { Topic = topic, Message = message });
            }

            SentMessages.Add((topic, message));
            return Task.FromResult(new DeliveryResult<string, byte[]>
            {
                Topic = topic,
                Partition = new Partition(0),
                Offset = new Offset(SentMessages.Count - 1),
                Message = message,
                Status = PersistenceStatus.Persisted
            });
        }

        public Task<DeliveryResult<string, byte[]>> ProduceAsync(
            TopicPartition topicPartition,
            Message<string, byte[]> message,
            CancellationToken cancellationToken = default) =>
            ProduceAsync(topicPartition.Topic, message, cancellationToken);

        public void Produce(string topic, Message<string, byte[]> message,
            Action<DeliveryReport<string, byte[]>>? deliveryHandler = null) =>
            throw new NotSupportedException();

        public void Produce(TopicPartition topicPartition, Message<string, byte[]> message,
            Action<DeliveryReport<string, byte[]>>? deliveryHandler = null) =>
            throw new NotSupportedException();

        public int Poll(TimeSpan timeout) => 0;

        public int Flush(TimeSpan timeout)
        {
            Flushed = true;
            return 0;
        }

        public void Flush(CancellationToken cancellationToken = default) => Flushed = true;
        public void InitTransactions(TimeSpan timeout) => throw new NotSupportedException();
        public void BeginTransaction() => throw new NotSupportedException();
        public void CommitTransaction(TimeSpan timeout) => throw new NotSupportedException();
        public void CommitTransaction() => throw new NotSupportedException();
        public void AbortTransaction(TimeSpan timeout) => throw new NotSupportedException();
        public void AbortTransaction() => throw new NotSupportedException();

        public void SendOffsetsToTransaction(IEnumerable<TopicPartitionOffset> offsets,
            IConsumerGroupMetadata groupMetadata, TimeSpan timeout) =>
            throw new NotSupportedException();

        public int AddBrokers(string brokers) => 0;

        public void SetSaslCredentials(string username, string password)
        {
        }

        public void Dispose() => Disposed = true;
    }
}
