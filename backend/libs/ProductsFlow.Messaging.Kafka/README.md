# ProductsFlow.Messaging.Kafka

Общая платформенная библиотека для работы с **Apache Kafka** (`Confluent.Kafka`) в микросервисах ProductsFlow (симметрично [`ProductsFlow.Messaging.RabbitMq`](../ProductsFlow.Messaging.RabbitMq/README.md)).

## Структура проекта

```text
ProductsFlow.Messaging.Kafka/
├── Configuration/
│   ├── KafkaClientOptions.cs       # Базовые параметры брокера (DataAnnotations)
│   └── KafkaConfigFactory.cs       # Acks.All, EnableIdempotence, Lz4, CooperativeSticky, ReadCommitted, EnableAutoCommit=false
├── Serialization/
│   ├── KafkaEnvelope.cs            # Общий транспортный конверт события/команды
│   ├── KafkaHeaders.cs             # Заголовки event-id, event-type, aggregate-id, traceparent, dlq-* и FormatDeadLetterTopic
│   └── KafkaMessageCodec.cs        # Encode / TryDecode без исключений + EncodeDeadLetter
├── Producers/
│   ├── IKafkaProducer.cs           # Контракт публикации и отправки в DLQ
│   └── ConfluentKafkaProducer.cs   # Ленивый идемпотентный продюсер + W3C traceparent + OTel-спаны + Flush() в Dispose
├── Outbox/
│   └── KafkaOutboxEventId.cs       # Детерминированный SHA-256 EventId на стеке (stackalloc)
├── Diagnostics/
│   └── KafkaDiagnostics.cs         # ActivitySource ("ProductsFlow.Messaging.Kafka")
└── README.md
```

## Граница ответственности

- В `ProductsFlow.Messaging.Kafka` живёт **только** сервисно-независимый транспорт.
- Имена топиков, доменные события, ключи партиционирования конкретных агрегатов и бизнес-обработчики остаются в адаптерах самих сервисов (`ProductsFlow.Order.Messaging.Kafka`, `ProductsFlow.Inventory.Messaging.Kafka`).
