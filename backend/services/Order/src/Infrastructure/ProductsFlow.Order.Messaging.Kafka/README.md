# ProductsFlow.Order.Messaging.Kafka — Целевой каркас Apache Kafka для Order

Структурный модуль интеграции `Order` с **Apache Kafka** (`src/Infrastructure/ProductsFlow.Order.Messaging.Kafka`).

## Топология топиков и модель доставки
- **`OrderKafkaTopics`:**
  - `productsflow.order.events.v1` — доменные события заказов (`PartitionKey = OrderId`);
  - `productsflow.order.saga.commands.v1` — команды оркестратора саги участникам (`PartitionKey = OrderId`);
  - `productsflow.order.saga.replies.v1` — ответы участников для consumer group `order-saga-orchestrator`.
- **`OrderKafkaEnvelope`:** неизменяемая огибающая события (`Topic`, `PartitionKey`, `EventType`, `PayloadJson`, `OccurredAtUtc`, `TraceContext`, `IdempotencyKey`).
- **`OrderKafkaOptions`** (секция `OrderKafka`): `BootstrapServers`, `ClientId`, `ConsumerGroupId`, `RequestTimeoutSeconds`, `EnableIdempotence = true`.
- **`IOrderEventProducer` / `PlaceholderOrderEventProducer`:** на Шаге 0 зафиксирован порт и безопасная заглушка для `Host.OutboxWorker` без подключения `Confluent.Kafka` — боевой продюсер/консьюмер Kafka подключается на этапе реализации инфраструктуры без изменения границ слоёв и хостов.
