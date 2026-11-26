# ProductsFlow.Order.Messaging.Kafka — Адаптер Apache Kafka (`Confluent.Kafka`)

Продакшен-адаптер Apache Kafka для микросервиса `Order` (`.NET 10 LTS`, `Confluent.Kafka 2.16.0`), построенный поверх общей платформенной библиотеки [`ProductsFlow.Messaging.Kafka`](../../../../../libs/ProductsFlow.Messaging.Kafka/README.md). Изолирован в отдельной инфраструктурной сборке: `Order.Domain` и `Order.Application` не имеют ссылок на `Confluent.Kafka` и `ProductsFlow.Messaging.Kafka` (закреплено в `OrderArchitectureTests`).

## Структура слоя

```text
ProductsFlow.Order.Messaging.Kafka/
├── Inject.cs                       # AddOrderKafkaMessaging(): валидация опций на старте, Producer, IOutboxTransport, ReplyProcessor
├── OrderKafkaOptions.cs            # BootstrapServers, ClientId, ConsumerGroupId, топики, LingerMs, BatchSizeBytes, MaxInFlight
├── OrderKafkaTopics.cs             # Канонические топики, FormatOrderPartitionKey(OrderId), ResolveTopic, DeadLetterTopic(.dlq.v1)
├── OrderKafkaConfigFactory.cs      # ProducerConfig (Acks.All, EnableIdempotence, Lz4) и ConsumerConfig (CooperativeSticky, ReadCommitted)
├── OrderKafkaEnvelope.cs           # Транспортный конверт события/команды заказа
├── OrderKafkaMessageCodec.cs       # Encode / TryDecode: PartitionKey = OrderId, UTF-8 JSON, заголовки event-id/event-type/traceparent
├── OrderKafkaTelemetry.cs          # ActivitySource("ProductsFlow.Order.Kafka"), OrderKafkaMetrics (Meter + TagList), [LoggerMessage]
├── IOrderEventProducer.cs          # Контракт публикации и отправки poison-pill в DLQ
├── ConfluentOrderEventProducer.cs  # Ленивый IProducer<string, byte[]> + OpenTelemetry + метрики + Flush(5s) в Dispose
├── OrderKafkaOutboxTransport.cs    # Реализация IOutboxTransport с детерминированным EventId (SHA-256) для ретраев
└── OrderKafkaReplyProcessor.cs     # Безопасная обработка ответов саги с изоляцией poison-pill в DLQ до коммита offset
```

## Топики и гарантии доставки

| Топик | Назначение | Ключ партиции | Гарантии |
|---|---|---|---|
| `productsflow.order.events.v1` | Доменные события (`order.completed.v1`) | `OrderId` (`"D"`) | `acks=all`, `enable.idempotence=true`, строгий FIFO по заказу |
| `productsflow.order.saga.commands.v1` | Исходящие команды саги (`inventory.*`, `payment.*`) | `OrderId` (`"D"`) | `acks=all`, сжатие `Lz4`, детерминированный `event-id` |
| `productsflow.order.saga.replies.v1` | Ответы участников саги | `OrderId` (`"D"`) | `EnableAutoCommit = false`, `CooperativeSticky`, `ReadCommitted` |
| `*.dlq.v1` | Dead Letter Queue (битые/неразбираемые сообщения) | Исходный ключ | Заголовки `dlq-source-topic` и `dlq-reason`, не блокирует партицию |

## Ключевые настройки `Confluent.Kafka`

1. **Продюсер (`OrderKafkaConfigFactory.CreateProducerConfig`):**
   - `Acks = Acks.All` + `EnableIdempotence = true` + `MaxInFlight = 5` — защита от потери сообщений и от дублирования/переупорядочивания при сетевых ретраях.
   - `CompressionType = CompressionType.Lz4`, `LingerMs = 5`, `BatchSize = 65536` — высокий throughput при минимальной задержке.
   - Ленивая инициализация `Lazy<IProducer<string, byte[]>>` — не открывает TCP-сокеты во время `BuildServiceProvider(ValidateOnBuild = true)` и вызывает `Flush(5s)` при graceful shutdown.
2. **Транспорт Transactional Outbox (`OrderKafkaOutboxTransport`):**
   - Вычисляет детерминированный `EventId` (первые 16 байт SHA-256 от `outbox.Id:AggregateId:EventType`), чтобы повторная отправка после таймаута несла тот же `event-id` для дедупликации консьюмеров.
   - Перехватывает `ProduceException<string, byte[]>` и возвращает `false`, позволяя `OrderOutboxWorker` запланировать экспоненциальный backoff (`Attempts + 1`, `NextAttemptAt`).
3. **Консьюмер и DLQ (`OrderKafkaConfigFactory.CreateConsumerConfig` + `OrderKafkaReplyProcessor`):**
   - `EnableAutoCommit = false` и `EnableAutoOffsetStore = false` — offset фиксируется вручную **только после** коммита в PostgreSQL (at-least-once).
   - `PartitionAssignmentStrategy = PartitionAssignmentStrategy.CooperativeSticky` — инкрементальная ребалансировка без Stop-The-World.
   - `IsolationLevel = IsolationLevel.ReadCommitted` — чтение только зафиксированных сообщений.
   - Некорректные сообщения (poison-pill) перенаправляются в `.dlq.v1`, после чего `ProcessAsync` возвращает `true`, позволяя зафиксировать offset и не тормозить всю партицию.
