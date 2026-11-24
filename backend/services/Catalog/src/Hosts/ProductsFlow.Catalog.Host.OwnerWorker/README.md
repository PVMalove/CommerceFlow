# ProductsFlow.Catalog.Host.OwnerWorker — Памятка хоста (Identity Owner Projection)

Изолированный фоновый воркер микросервиса `Catalog`, отвечающий за синхронизацию локальной таблицы `dbo.owner_read_model` (и Transactional Inbox `dbo.processed_messages`) в **MS SQL Server Write DB** по событиям `user.*.v1` из RabbitMQ (`catalog.user-events`).

---

## Структура хоста

```text
ProductsFlow.Catalog.Host.OwnerWorker/
├── Program.cs                                             # Generic Host: целевой MS SQL Server (или legacy Postgres по флагу), без --migrate!
├── Inject.cs                                              # AddCatalogSqlServerOwnerWorker (целевой) + AddCatalogProjectionWorker (совместимый Postgres)
├── CatalogWorkerOptions.cs                                # Address, Username, Password, QueueName ("catalog.user-events"), RetryStages, ReconnectDelay
├── CatalogOwnerProjectionWorker.cs                        # BackgroundService: подписка на user.*.v1, manual ACK после commit, цикл переподключения
└── CatalogOwnerProjectionWorkerLog.cs                     # [LoggerMessage] Source Generator (0 боксинга, без учётных данных и payload)
```

---

## Жёсткие правила хоста

1. **Никакого HTTP-клиента `Identity` и никаких миграций внутри воркера:** в [`Inject.cs`](Inject.cs) вызывается узкий `AddCatalogOwnerProjection()`, а схема БД накатывается исключительно через [`Host.Migrator`](../ProductsFlow.Catalog.Host.Migrator/README.md).
2. **Атомарность Inbox + OwnerReadModel (Exactly-Once Effect):** `ApplyIdentityEventHandler` открывает одну физическую транзакцию (`ICatalogUnitOfWork`), атомарно фиксирует `messageId` в `dbo.processed_messages` (`TryClaimAsync`) и условно обновляет `role` / `is_active` по независимым версиям `role_version` / `activity_version` — только после `CommitAsync` воркер возвращает управление `RabbitMqEventSubscription` для отправки `BasicAck`!
3. **Защита от переупорядочения и дублей:** повторная доставка сообщения с тем же `MessageId` отсекается первичным ключом `PK_processed_messages` (код `2627` в MS SQL Server / `23505` в PostgreSQL), а устаревшее частичное событие не затирает более свежие поля.
4. **Отделён от `Host.ReadModelWorker`:** `Host.OwnerWorker` обновляет строго согласованную таблицу `owner_read_model` в write-БД (которая нужна для `GetCheckoutQuote` и `ListProducts`!), а `Host.ReadModelWorker` независимо обновляет денормализованную витрину в PostgreSQL Read-Model БД.

---

## Теоретическая основа хоста

### 1. Зачем `Catalog` держит `owner_read_model` в write-БД, если есть синхронный `IdentityClient`
- Синхронный `IdentityClient` вызывается на **мутирующих командах** (`Create`, `Update`, `Delete`, `GetAudit`) для мгновенной проверки прав актора.
- Но при проверке **видимости чужого товара** в `GetCheckoutQuote` (для `Order` по gRPC!) и `ListProducts` нужно знать, активен ли **продавец товара** (`owner_is_active`). Делать HTTP-запрос в `Identity` ради проверки владельца каждого товара на витрине недопустимо — локальная проекция `owner_read_model` отвечает за < 1 мс и продолжает работать при сбоях `Identity`.

### 2. Transactional Inbox + Manual ACK + Retry TTL
- Брокер RabbitMQ гарантирует доставку **at-least-once**: при падении пода между `COMMIT` в SQL Server и отправкой `BasicAck` брокер доставит то же событие повторно.
- Поскольку `processed_messages` и `owner_read_model` обновляются в **одной ACID-транзакции SQL Server**, повторное сообщение гарантированно увидит свой `message_id` в `processed_messages` и завершится как безопасный no-op.
- При временной недоступности БД обработчик возвращает ошибку, воркер бросает исключение → `RabbitMqEventSubscription` переносит сообщение в `catalog.user-events.retry.5s` → `.retry.30s` → `.retry.2m` → `.dlq`.

---

## Карта паттернов хоста

| Паттерн | Где реализован в коде | Зачем нужен |
|---|---|---|
| **Transactional Inbox Consumer** | `CatalogOwnerProjectionWorker` → `ApplyIdentityEventHandler` | Обеспечивает идемпотентность обработки событий `user.*.v1` в одной транзакции БД. |
| **Manual ACK after Commit** | `RabbitMqEventSubscription` (`autoAck: false`) | Исключает потерю событий при аварийном завершении процесса. |
| **Explicit Reconnect Loop** | `CatalogOwnerProjectionWorker.ExecuteAsync` | Детерминированно восстанавливает подключение и топологию очередей после сбоев брокера. |
| **Narrow DI Composition** | `AddCatalogOwnerProjection()` в [`Inject.cs`](Inject.cs) | Держит минимальный граф зависимостей без HTTP-клиента Identity, OpenSearch и MinIO. |

---

## Конструкции C# и внутреннее устройство .NET в этом хосте

1. **`IOptionsMonitor<CatalogWorkerOptions>` + `ValidateOnStart()`:** проверяет URI брокера, непустые учётные данные, положительный `ReconnectDelay` и длину имён всех retry-очередей (≤ 255 байт UTF-8 по спецификации AMQP 0-9-1) при запуске хоста.
2. **`[LoggerMessage]` (`CatalogOwnerProjectionWorkerLog`):** структурированные логи жизненного цикла без боксинга и без утечки пароля RabbitMQ и тела событий.
3. **`ConsumerDispatchConcurrency = 1` + `BasicQos(0, 1, false)`:** строго последовательная обработка доставок на канале без гонок и лишнего потребления памяти.

---

## Антипаттерны, которые мы рассмотрели и осознанно НЕ взяли

| Антипаттерн | В чём скрытая опасность | Что используем вместо него |
|---|---|---|
| **Запуск `Database.MigrateAsync()` из `Host.OwnerWorker`** | Гонка DDL-блокировок с `Host.Migrator` и другими воркерами при деплое. | Полностью убрано из `Program.cs`; DDL применяет только `Host.Migrator`. |
| **Подтверждение `BasicAck` до коммита транзакции (`autoAck: true`)** | При сбое SQL Server или `OOMKilled` событие теряется навсегда → заблокированный продавец остаётся активным на витрине. | `autoAck: false`, `BasicAck` только после успешного `CommitAsync()`. |
| **Использование `AutomaticRecoveryEnabled = true` в RabbitMQ** | Непредсказуемое восстановление retry/DLQ топологии и каналов подтверждения. | Явный цикл переподключения в `BackgroundService` с `TimeProvider`. |
| **Передача паролей внутри AMQP URI (`amqp://user:pass@host`)** | Высокий риск случайной утечки пароля в логи и стектрейсы. | Валидация `uri.UserInfo.Length == 0` на старте; логин/пароль задаются отдельными секретами K8s. |
