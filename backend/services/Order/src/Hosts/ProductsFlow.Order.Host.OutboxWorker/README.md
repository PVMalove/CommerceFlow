# ProductsFlow.Order.Host.OutboxWorker — Изолированный ретранслятор Outbox → Apache Kafka

Фоновый воркер (`mcr.microsoft.com/dotnet/runtime:10.0`, Server GC + DATAS).

## Назначение
- Периодически выбирает неопубликованные записи из PostgreSQL `outbox_messages` через `FOR UPDATE SKIP LOCKED` (`IOutboxTransactionFactory`) и передаёт их в `IOrderEventProducer` (`Order.Messaging.Kafka`) с ключом партиционирования по `OrderId`.
- Полностью изолирован от `Order.Sagas`, `MassTransit`, `RabbitMQ` и `Microsoft.AspNetCore.App` (Bulkhead Pattern — проверяется тестом `OrderArchitectureTests.HostOutboxWorkerIsIsolatedFromMassTransitAndRabbitMq`).
- Конфигурация: секции `OrderPostgres`, `OrderKafka`, `OrderOutboxWorker`, `Observability`.
