# ProductsFlow.Order.Host.Migrator — Хост миграций Order (Pre-Deploy Job)

Изолированный консольный хост миграций (`.NET 10 LTS`, `mcr.microsoft.com/dotnet/runtime:10.0`, 0 зависимостей от ASP.NET Core, Kafka и RabbitMQ).

## Ответственность
- Идемпотентно применяет базовую SQL-схему PostgreSQL Order (`001_initial.sql`, проверка `to_regclass('public.carts') IS NULL`) и EF Core миграции схемы саги (`order_saga`, `OrderSagaDbContext.Database.MigrateAsync`).
- Разбор CLI вынесен в `OrderMigratorCommandLine.Parse(args)` — допускается ровно одна команда `--migrate` с отклонением неизвестных флагов.
- `HostOptions.ShutdownTimeout = 25s`, логирование через `[LoggerMessage]` (`OrderMigratorLog`) и `ProductsFlow.Observability.Core` без утечки строк подключения.
- Запускается исключительно как Kubernetes Pre-Deploy Job до раскатки новых подов `Host.Api`, `Host.OutboxWorker` и `Host.SagaWorker`.
