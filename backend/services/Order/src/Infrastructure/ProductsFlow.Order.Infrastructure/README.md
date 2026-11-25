# ProductsFlow.Order.Infrastructure — EF Core Persistence и Checkout Transaction

Переходный инфраструктурный проект `Order` (`src/Infrastructure/ProductsFlow.Order.Infrastructure`), сохраняющий текущие EF Core маппинги (`OrderDbContext`), SQL-миграцию `Migrations/001_initial.sql`, репозитории PostgreSQL (`PostgresOrderRepository`, `PostgresCartRepository`, `PostgresIdempotencyKeyRepository`, `PostgresSagaCommandOutboxRepository`, `PostgresProcessedMessageRepository`) и общую транзакцию `MassTransitCheckoutTransactionFactory` (`OrderDbContext` + `OrderSagaDbContext` в одной физической транзакции PostgreSQL).

- Точка DI-регистрации: `Inject.cs` (с сохранением обратной совместимости существующих методов `DependencyInjection.cs` для интеграционных тестов).
