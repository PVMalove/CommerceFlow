# ProductsFlow.Catalog.Host.OutboxWorker — Памятка хоста (Transactional Outbox Relay)

Выделенный фоновый хост-ретранслятор (Outbox Relay) микросервиса `Catalog`. Забирает неопубликованные доменные события из `dbo.outbox_messages` (**MS SQL Server Write DB**) с конкурентной блокировкой `WITH (UPDLOCK, READPAST, ROWLOCK)` и гарантированно публикует их в RabbitMQ с включёнными **Publisher Confirms**.

---

## Структура хоста

```text
ProductsFlow.Catalog.Host.OutboxWorker/
├── Program.cs                                             # Generic Host: целевой MS SQL Server (или legacy Postgres по флагу), без --migrate!
├── Inject.cs                                              # AddCatalogSqlServerOutboxWorker (целевой) + AddCatalogOutboxWorker (совместимый Postgres)
├── CatalogOutboxOptions.cs                                # Address, Username, Password, BatchSize (50), PublishTimeout (5s), PollInterval (1s), ReconnectDelay (5s)
├── CatalogOutboxPublisherFactory.cs                       # Прямой new OutboxPublisher(...) без рефлексии ActivatorUtilities + IOptionsMonitor
├── CatalogOutboxWorker.cs                                 # BackgroundService: объявление обеих очередей проекций + polling-цикл + Publisher Confirms
└── CatalogOutboxWorkerLog.cs                              # [LoggerMessage] Source Generator (0 боксинга, без строк подключения и payload)
```

---

## Жёсткие правила хоста

1. **Гарантия доставки At-Least-Once через Publisher Confirms:** строка в `dbo.outbox_messages` получает `published_at = @now` **исключительно после получения брокерного подтверждения `BasicAck` (Publisher Confirm)** от RabbitMQ. При таймауте или `Nack` увеличивается `attempts` и выставляется экспоненциальный `next_attempt_at`.
2. **Безопасное горизонтальное масштабирование (`replicas: 2+` в K8s):** в целевом режиме используется `SqlServerOutboxTransactionFactory` с хинтом **`WITH (UPDLOCK, READPAST, ROWLOCK)`** поверх прямого `SqlCommand` (0 аллокаций EF Core `DbContext` на каждый тик polling!) — несколько реплик воркера параллельно разбирают разные пачки без дублирования и без deadlock `1205`.
3. **Предварительное объявление durable-очередей проекций:** при подключении [`CatalogOutboxWorker.cs`](CatalogOutboxWorker.cs) идемпотентно объявляет обе downstream-очереди — **`catalog.search-events`** (`Host.SearchWorker`) и **`catalog.read-model-events`** (`Host.ReadModelWorker`) — чтобы ни одно событие `product.*.v2` не потерялось в RabbitMQ Exchange до первого старта воркеров-консьюмеров!
4. **Никакой рефлексии в горячем пути и никаких миграций при старте:** в [`CatalogOutboxPublisherFactory.cs`](CatalogOutboxPublisherFactory.cs) убран `ActivatorUtilities.CreateInstance`, а из [`Program.cs`](Program.cs) полностью удалена логика `--migrate`.

---

## Теоретическая основа хоста

### 1. Почему Outbox Relay вынесен в отдельный процесс, а не живёт в `Host.Api`
- Если запускать фоновый polling Outbox внутри `Host.Api`, при автоскейлинге API до 20 подов под нагрузкой чтения каталога мы получим 20 лишних polling-циклов, конкурирующих за `dbo.outbox_messages`, а деградация RabbitMQ начнёт влиять на память и пулы соединений API.
- Выделенный `Host.OutboxWorker` масштабируется независимо (обычно 2 реплики для отказоустойчивости Active-Active), имеет минимальный образ `dotnet/runtime:10.0` без ASP.NET Core и изолирует жизненный цикл AMQP-публикации.

### 2. Как работает гарантированная доставка (Dual Write Prevention)
1. Команда `Host.Api` в **одной ACID-транзакции SQL Server** сохраняет события в `dbo.event_store_events`, обновляет `dbo.products`, пишет аудит и вставляет строки в `dbo.outbox_messages` (`published_at IS NULL`).
2. `Host.OutboxWorker` захватывает до `BatchSize` (50) готовых строк через `UPDATE … OUTPUT`. Срок и токен аренды сохраняются до отправки. При наличии пакета следующий проход начинается сразу. После пустого результата воркер ждёт `PollInterval` (1 с).
3. Для каждой строки отправляется сообщение в RabbitMQ с `Persistent = true` и ожидается Publisher Confirm (ограниченный `PublishTimeout = 5s` через связанный `CancellationTokenSource`).
4. Результат пакета сохраняется одним SQL-оператором. Условия обновления проверяют токен аренды. После подтверждения строки исключаются из фильтрованного индекса неопубликованных сообщений.

---

## Карта паттернов хоста

| Паттерн | Где реализован в коде | Зачем нужен |
|---|---|---|
| **Transactional Outbox Relay (Polling Publisher)** | `CatalogOutboxWorker` + `OutboxPublisher` | Устраняет проблему Dual Write между SQL Server и RabbitMQ. |
| **Короткий захват и аренда** | `SqlServerOutboxTransactionFactory` | Позволяет держать 2+ реплики Outbox-воркера в режиме Active-Active. |
| **Broker Publisher Confirms + Exponential Backoff** | `RabbitMqOutboxTransport` + `OutboxPublisher` | Предотвращает потерю событий при падении ноды RabbitMQ и защищает брокер от шторма ретраев. |
| **Proactive Durable Topology Declaration** | `CatalogOutboxWorker.ExecuteAsync` | Гарантирует существование очередей `catalog.search-events` и `catalog.read-model-events` до первой публикации. |

---

## Конструкции C# и внутреннее устройство .NET в этом хосте

1. **Прямое создание `new OutboxPublisher(...)` в `CatalogOutboxPublisherFactory`:** замена `ActivatorUtilities.CreateInstance` на прямое внедрение `IOutboxTransactionFactory` и `TimeProvider` убирает runtime-рефлексию и гарантирует проверку зависимостей на `ValidateOnBuild = true`.
2. **`IOptionsMonitor<CatalogOutboxOptions>`:** читает `PollInterval` между проходами. `BatchSize` и `PublishTimeout` применяются при создании издателя, а `ParallelPublishers` при старте процесса.
3. **Прямой `SqlCommand` под капотом `SqlServerOutboxTransactionFactory`:** нулевая аллокация EF Core `DbContext` на 86 400 тиков polling в сутки.
4. **`[LoggerMessage]` (`CatalogOutboxWorkerLog`):** нулевой боксинг при логировании сбоев переподключения.

---

## Антипаттерны, которые мы рассмотрели и осознанно НЕ взяли

| Антипаттерн | В чём скрытая опасность | Что используем вместо него |
|---|---|---|
| **Публикация в RabbitMQ без Publisher Confirms (fire-and-forget)** | При перезапуске брокера буфер сокета успевает принять байты, но сообщение не сохраняется на диск — тихая потеря событий! | Выделенный канал Publisher Confirms с `PublishTimeout`. |
| **Публикация в RabbitMQ прямо из обработчика команды `Host.Api`** | Dual Write: коммит БД прошёл, а RabbitMQ упал (или наоборот) — рассинхрон с `Search` и `ReadModel`. | Запись в `dbo.outbox_messages` в транзакции БД + асинхронный `Host.OutboxWorker`. |
| **Polling Outbox внутри `Host.Api` через `IHostedService`** | Связывает масштабирование HTTP-трафика с нагрузкой polling на SQL Server. | Независимый хост `Host.OutboxWorker` (`dotnet/runtime:10.0`). |
| **`ActivatorUtilities.CreateInstance` внутри `CatalogOutboxPublisherFactory`** | Скрывает зависимости от `ValidateOnBuild` и использует рефлексию. | Явные параметры конструктора и прямой `new OutboxPublisher(...)`. |
