# ProductsFlow.Order.Host.Migrator — K8s PreSync Job миграций PostgreSQL

Отдельный консольный хост (`mcr.microsoft.com/dotnet/runtime:10.0`, Workstation GC `DOTNET_gcServer=0`).

## Назначение
- Единственный владелец DDL для микросервиса `Order` (запускается с аргументом `--migrate` в ArgoCD `PreSync` Hook до выкатки API и воркеров).
- Применяет идемпотентный SQL-скрипт основной схемы `Order` (`Migrations/001_initial.sql`) через `OrderPostgres:ConnectionString` и EF Core миграции схемы саги `order_saga` (`OrderSagaDbContext`) через `OrderMigrator:SagaConnectionString`.
- Использует чистый `ProductsFlow.Observability.Core` без `Microsoft.AspNetCore.App` и без запуска брокера сообщений.
