# ProductsFlow.Persistence.Postgres — Платформенный адаптер PostgreSQL

Общая инфраструктурная библиотека для работы с **PostgreSQL** (`Npgsql` + `Npgsql.EntityFrameworkCore.PostgreSQL` + `Pandatech.EFCore.PostgresExtensions`), используемая перенесёнными сервисами `Order`, `Inventory` (Write DB), `Identity`, а также `Payment` и `Support` (перенос на паузе).

Не зависит ни от одного конкретного микросервиса — ссылается только на `ProductsFlow.Kernel.Platform` и драйверы PostgreSQL.

---

## Структура библиотеки

```text
libs/ProductsFlow.Persistence.Postgres/
├── EntityFramework/
│   ├── Models/
│   │   ├── EventStreamRow.cs               # Заголовок потока событий (aggregate_type, aggregate_id, version)
│   │   ├── StoredEventRow.cs               # Запись события Event Store (jsonb, event_id unique)
│   │   ├── EventOutboxRow.cs               # Таблица outbox_messages (attempts, next_attempt_at, published_at)
│   │   └── CommandInboxRow.cs              # Таблица command_inbox для дедупликации входящих команд
│   ├── Configurations/                     # Fluent API конфигурации EF Core для 4 таблиц
│   ├── PostgresStorageContext.cs           # Привязка DbContext к активному соединению/транзакции
│   ├── PostgresAtomic.cs                   # Вложенная атомарность через SAVEPOINT / ROLLBACK TO SAVEPOINT
│   └── PostgresInsert.cs                   # Идемпотентная вставка TryAddAsync с перехватом SqlState 23505
├── EventSourcing/
│   └── PostgresEventStore.cs               # Реализация IEventStore поверх PostgreSQL (FOR UPDATE + ExpectedVersion)
├── Outbox/
│   ├── PostgresTransactionalEventOutbox.cs # Запись событий в outbox_messages внутри текущей транзакции Unit of Work
│   ├── PostgresOutboxTransaction.cs        # Конкурентный захват батча через FOR UPDATE SKIP LOCKED
│   ├── PostgresOutboxFactory.cs            # Фабрика IOutboxTransactionFactory поверх NpgsqlDataSource
│   └── PostgresEventOutbox.cs              # Вспомогательная сериализация и упаковка outbox-сообщений
└── Inbox/
    ├── IPostgresCommandTransaction.cs
    ├── PostgresCommandTransaction.cs       # Идемпотентная обработка команд через command_inbox
    └── PostgresCommandTransactionFactory.cs
```

---

## Ключевые механизмы

1. **Защита транзакции через `SAVEPOINT` (`PostgresAtomic` / `PostgresInsert`):** в PostgreSQL любая ошибка (включая конфликт уникальности `23505`) переводит всю транзакцию в состояние `aborted` (`25P02`). `PostgresAtomic` и `PostgresInsert.TryAddAsync` оборачивают операцию в `SAVEPOINT`, откатывают только точку сохранения и очищают `ChangeTracker`, оставляя внешнюю транзакцию живой.
2. **Competing Consumers без блокировок (`FOR UPDATE SKIP LOCKED`):** `PostgresOutboxTransaction` захватывает пачку неопубликованных записей через `FOR UPDATE SKIP LOCKED`, позволяя горизонтально масштабировать `Host.OutboxWorker` без гонок и deadlock.
3. **Симметрия с MS SQL Server:** сравнительная таблица механизмов PostgreSQL и MS SQL Server приведена в [`ProductsFlow.Persistence.SqlServer/README.md`](../ProductsFlow.Persistence.SqlServer/README.md).
