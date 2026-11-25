# ProductsFlow.Order.Host.SagaWorker — Изолированный хост оркестратора саги

Фоновый воркер (`mcr.microsoft.com/dotnet/runtime:10.0`, Server GC + DATAS).

## Назначение
- Исполняет `OrderSagaStateMachine` (MassTransit + PostgreSQL `order_saga` + RabbitMQ) и фоновый `OrderSagaTimeoutWorker` (`FOR UPDATE SKIP LOCKED` по дедлайнам саги).
- Настраивается через секцию `OrderSagaWorker` (`IOptionsMonitor<OrderSagaWorkerOptions>` + `ValidateOnStart()`).
- Использует `ProductsFlow.Observability.Core` (без `Microsoft.AspNetCore.App`) и не выполняет DDL-миграции.
- Горизонтально масштабируется отдельно от HTTP API (`HPA` + `PDB` в Kubernetes).
