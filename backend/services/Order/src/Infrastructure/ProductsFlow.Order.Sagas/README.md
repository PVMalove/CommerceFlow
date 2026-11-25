# ProductsFlow.Order.Sagas — MassTransit State Machine оркестратора саги

Оркестратор распределённой саги оформления заказа (`src/Infrastructure/ProductsFlow.Order.Sagas`).

## Что внутри
- `OrderSagaStateMachine` и `OrderSagaState` (хранение в PostgreSQL, схема `order_saga`, pessimistic locking + EF Core Transactional Outbox / Inbox MassTransit).
- Шаги оркестрации: резервирование в `Inventory` → авторизация в `Payment` → выделение товара → списание; при сбоях или таймаутах — детерминированная компенсация с защитой `CompensationVersion` и сверкой при неизвестном статусе списания.
- `OrderSagaTimeoutDispatcher` / `OrderSagaTimeoutWorker` — опрос просроченных дедлайнов в PostgreSQL через `FOR UPDATE SKIP LOCKED`.
- `Inject.cs` — точка регистрации state machine и persistence-миграций (используется `Host.SagaWorker` и `Host.Migrator`).
