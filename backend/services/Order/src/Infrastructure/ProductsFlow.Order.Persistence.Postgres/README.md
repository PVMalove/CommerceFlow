# ProductsFlow.Order.Persistence.Postgres — Адаптер PostgreSQL микросервиса Order

Целевой адаптер хранения и Transactional Outbox микросервиса `Order` на базе `Npgsql 10` и `ProductsFlow.Persistence.Postgres`.

## Возможности
- **Единый пул `NpgsqlDataSource`:** создаётся один раз как `Singleton` поверх валидируемых на старте `OrderPostgresOptions` (`ConnectionString`, `CommandTimeoutSeconds`, `MaxPoolSize`, `MinPoolSize`, `ConnectionIdleLifetimeSeconds`).
- **Transactional Outbox:** регистрирует `IOutboxTransactionFactory` (`PostgresOutboxFactory`) с `FOR UPDATE SKIP LOCKED` для конкурентной безопасной работы нескольких реплик `Host.OutboxWorker`.
- **Readiness Probe:** `IOrderPostgresReadinessProbe` (`NpgsqlOrderPostgresReadinessProbe`) выполняет лёгкий `SELECT 1` с отменой по токену для `/health/ready` (`Host.Api`).
- **Изоляция от воркеров:** не запускает фоновые задачи и не зависит от ASP.NET Core или брокеров сообщений.
