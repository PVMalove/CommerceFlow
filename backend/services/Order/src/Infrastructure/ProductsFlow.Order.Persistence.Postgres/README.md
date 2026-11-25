# ProductsFlow.Order.Persistence.Postgres — Целевой адаптер PostgreSQL Order

Инфраструктурный модуль работы с PostgreSQL для `Order` (`src/Infrastructure/ProductsFlow.Order.Persistence.Postgres`).

## Состав
- `OrderPostgresOptions` (секция `OrderPostgres`, `IOptionsMonitor<T>` + `ValidateDataAnnotations().ValidateOnStart()` + проверка синтаксиса `NpgsqlConnectionStringBuilder`).
- `IOrderPostgresReadinessProbe` / `NpgsqlOrderPostgresReadinessProbe` — быстрая проверка готовности PostgreSQL для `/health/ready` (`SELECT 1` с linked `CancellationToken`).
- `Inject.cs` (`AddOrderPostgresPersistence(...)`) — единая точка подключения `Singleton NpgsqlDataSource`, `OrderDbContext`, репозиториев и `IOutboxTransactionFactory` (`FOR UPDATE SKIP LOCKED` из `ProductsFlow.Persistence.Postgres`).
