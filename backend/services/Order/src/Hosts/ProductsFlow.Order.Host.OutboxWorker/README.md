# ProductsFlow.Order.Host.OutboxWorker — Воркер публикации Outbox → Apache Kafka

Изолированный фоновый хост (`.NET 10 LTS`, `mcr.microsoft.com/dotnet/runtime:10.0`, 0 зависимостей от ASP.NET Core, `Order.Sagas`, MassTransit и RabbitMQ — проверено `OrderArchitectureTests.HostOutboxWorkerIsIsolatedFromMassTransitAndRabbitMq`).

## Ответственность
- Читает неопубликованные записи `outbox_messages` батчами через `FOR UPDATE SKIP LOCKED` (`PostgresOutboxFactory`) — безопасно горизонтально масштабируется.
- Доставляет события в Apache Kafka (`productsflow.order.events.v1` / `productsflow.order.saga.commands.v1`) через `IOutboxTransport` (`OrderKafkaOutboxTransport`) с детерминированным SHA-256 `EventId`, `PartitionKey = OrderId`, `acks=all`, идемпотентностью и сжатием `Lz4`.
- При временной ошибке брокера (`ProduceException`) переводит запись в экспоненциальный backoff (`Attempts + 1`, `2ⁿ` секунд с потолком `5 мин`), не теряя и не зацикливая сообщение.
- `HostOptions.ShutdownTimeout = 25s` гарантирует завершение текущей транзакции и `producer.Flush(5s)` при `SIGTERM`.
- Подключён `ProductsFlow.Observability.Core` с `OrderKafkaDiagnostics.SourceName` (спаны + метрики `order.kafka.*`).
