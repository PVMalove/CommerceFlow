# ProductsFlow.Order.Host.SagaWorker — Хост оркестрации саги Order

Изолированный фоновый воркер (`.NET 10 LTS`, `mcr.microsoft.com/dotnet/runtime:10.0`, 0 зависимостей от ASP.NET Core).

## Ответственность
- **MassTransit + RabbitMQ + `OrderSagaTimeoutWorker`:** выполняет машину состояний саги (`OrderSagaStateMachine`), EF Core Pessimistic Concurrency (`OrderSagaDbContext`) и фоновый контроль таймаутов (`OperationTimeoutSeconds`).
- **Apache Kafka Saga Reply Consumer (`OrderKafkaSagaReplyWorker` + `OrderSagaKafkaReplyHandler`):**
  - Активируется флагом `OrderSagaWorker:EnableKafkaReplyConsumer = true`;
  - Читает топик `productsflow.order.saga.replies.v1` с `CooperativeSticky`, `ReadCommitted`, `EnableAutoCommit = false`, `EnableAutoOffsetStore = false`;
  - Маршрутизирует ответы (`inventory.reserved.v1`, `payment.authorized.v1`, `inventory.allocated.v1`, `payment.captured.v1`, `inventory.released.v1`) в CQRS-обработчики `Order.Application.Sagas.Commands`;
  - Изолирует битые сообщения и невалидный JSON в `.dlq.v1` и фиксирует offset (`StoreOffset` + `Commit`) строго после коммита БД или записи в DLQ;
  - При `SIGTERM` (`HostOptions.ShutdownTimeout = 25s`) вызывает `consumer.Close()` для немедленной передачи партиций соседним подам.
- **Observability Core:** экспортирует `OrderApplicationMetrics.MeterName`, `OrderKafkaDiagnostics.SourceName` и `ProductsFlow.Order.Sagas`.
