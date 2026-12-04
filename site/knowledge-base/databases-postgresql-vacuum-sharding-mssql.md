# Реляционные БД: PostgreSQL (`VACUUM`, партиции, пул) и MS SQL Server (N+1, `INCLUDE`, Event Sourcing)

Конспект по эксплуатации и оптимизации реляционных СУБД под высокой нагрузкой: почему сетевой I/O внутри SQL-транзакции убивает пул по закону Литтла, устройство `VACUUM` и борьба с bloat в PostgreSQL, партиционирование vs шардирование, устранение N+1 и `Key Lookup` в MS SQL Server, а также реализация Event Sourcing в MS SQL.

## 1. Почему сетевой I/O внутри SQL-транзакции убивает пул соединений

**Суть.** Закон Литтла связывает среднее число занятых соединений пула `L` со скоростью потока `λ` (RPS) и временем удержания соединения `W`:

```text
L = λ × W
```

### Пример в цифрах при нагрузке 200 RPS

| Сценарий | Длительность транзакции `W` | Занятых соединений `L = 200 × W` | Состояние пула на 20–30 соединений |
| --- | --- | --- | --- |
| Чистая локальная транзакция (`INSERT deals` + `INSERT outbox`) | 3 мс (`0.003 с`) | `0.6` (~1 соединение) | Загружен на 5%. |
| Внутрь транзакции вставлен внешний HTTP/gRPC вызов | 150 мс (`0.15 с`) | `30` соединений | Забит на 100%, начинаются очереди. |
| Внешний сервис моргнул до 1 секунды | 1000 мс (`1.0 с`) | `200` соединений | Мгновенное исчерпание пула (`ConnectionTimeout`). |

### Что происходит физически внутри .NET и PostgreSQL

- **В .NET (Npgsql / EF Core):** запросы встают в очередь пула и через `ConnectionTimeout` (15 с) падают с `NpgsqlException: The connection pool has been exhausted`.
- **В PostgreSQL:** каждое соединение — отдельный процесс ОС (`idle in transaction`), удерживающий память и **строковые блокировки** (например, от `UPDATE` или `FOR UPDATE`) на все 150–1000 мс.
- **Table Bloat:** старейший открытый `xmin` (системный ID транзакции создания версии строки в PostgreSQL — используется как бесплатный токен оптимистической блокировки (IsRowVersion)) не позволяет `VACUUM` удалять мёртвые кортежи во всей базе.

### Правильный паттерн: «Короткие транзакции + Outbox»

```text
[ Шаг 1: Быстрая транзакция БД (2–3 мс) ]
  • Сохраняем черновик (status = 'Pending') + задачу в outbox_messages
  • COMMIT -> соединение МГНОВЕННО возвращено в пул
             │
             ▼
[ Шаг 2: Вне транзакции (Worker / Channel<T>) ]
  • Сетевой вызов к внешнему API (пусть идёт хоть 5 сек — пул БД свободен)
             │
             ▼
[ Шаг 3: Вторая короткая транзакция БД (2–3 мс) ]
  • Обновляем статус сделки и делаем COMMIT
```

## 2. `VACUUM`, MVCC, Table Bloat и XID Wraparound в PostgreSQL

**Суть.** В MVCC операции `UPDATE` и `DELETE` не стирают строки физически, а помечают их номером транзакции `xmax` — после завершения всех видящих их транзакций они становятся **мёртвыми кортежами (dead tuples)**. `VACUUM` освобождает место внутри страниц для новых вставок (обновляет **Free Space Map, FSM**), обновляет **Visibility Map (VM)** для работы `Index-Only Scan` и предотвращает переполнение 32-битного счётчика транзакций (**Transaction ID Wraparound**, лимит ~2.1 млрд) через операцию **Freeze** (`FrozenTransactionId`).

### Стандартный `VACUUM` vs `VACUUM FULL`

| Критерий | Стандартный `VACUUM` / `autovacuum` | `VACUUM FULL` |
| --- | --- | --- |
| Блокировка | `ShareUpdateExclusiveLock` — не блокирует `SELECT`/`INSERT`/`UPDATE`/`DELETE`. | `AccessExclusiveLock` — **намертво блокирует таблицу даже на чтение!** |
| Возврат места ОС | Не уменьшает файл на диске; помечает место свободным внутри страниц (FSM). | Переписывает таблицу в новый файл без дыр и возвращает место ОС. |
| Ресурсы и прод | Плавно работает в фоне (`vacuum_cost_limit`). Безопасен. | Требует свободное место равное размеру таблицы, грузит I/O на 100%. На проде под нагрузкой запрещён (используют `pg_repack`). |

### Кейс Outbox и защита от bloat

При 500 000 сообщений/сутки и ежедневном `DELETE` таблица `outbox_messages` (таблица исходящих сообщений (Outbox) — почтовая метафора Outbox/Inbox сразу задаёт направление потока и гарантию доставки) раздулась с 200 МБ до 40–45 ГБ при 5 000 живых строк.

- **Тюнинг `autovacuum` для горячей таблицы:**

```sql
ALTER TABLE outbox_messages SET (
    autovacuum_vacuum_scale_factor = 0.05, -- запускать при 5% мёртвых строк вместо 20%
    autovacuum_vacuum_cost_limit = 1000
);
```

- **Ограничение долгих транзакций:** обязательны `idle_in_transaction_session_timeout` (например, 30 с) и `statement_timeout`, иначе зависшая транзакция держит `backend_xmin` и тормозит очистку всей БД.
- **Радикальное решение:** партиционирование по дате и `DROP TABLE` старых секций вместо `DELETE`.

## 3. Партиционирование и шардирование в PostgreSQL

**Суть.** **Партиционирование** делит одну таблицу на физические секции *внутри одного инстанса* (ускоряя выборки через **Partition Pruning** и заменяя `DELETE` на мгновенный `DROP TABLE`). **Шардирование** распределяет данные *между несколькими независимыми серверами* (Citus, `postgres_fdw`) ради масштабирования CPU, RAM и диска.

### Декларативное партиционирование (`RANGE`, `LIST`, `HASH`)

```sql
CREATE TABLE outbox_messages (
    id UUID NOT NULL,
    created_at TIMESTAMPTZ NOT NULL,
    event_type VARCHAR(128) NOT NULL,
    payload JSONB NOT NULL,
    PRIMARY KEY (id, created_at) -- ключ партиционирования ОБЯЗАН входить в PK!
) PARTITION BY RANGE (created_at);

CREATE TABLE outbox_messages_2026_11 PARTITION OF outbox_messages
    FOR VALUES FROM ('2026-11-01 00:00:00+00') TO ('2026-12-01 00:00:00+00');

CREATE TABLE outbox_messages_2026_12 PARTITION OF outbox_messages
    FOR VALUES FROM ('2026-12-01 00:00:00+00') TO ('2027-01-01 00:00:00+00');

-- Мгновенная очистка за 1 мс без bloat и VACUUM:
DROP TABLE outbox_messages_2026_11;
```

- **Плюсы:** у каждой секции свой компактный B-Tree индекс (помещается в `shared_buffers`), изолированный `VACUUM`, static/dynamic Partition Pruning.
- **Ограничения:** нет глобальных уникальных индексов (ключ партиционирования обязан входить в `PRIMARY KEY` / `UNIQUE`); избыточное число партиций (> 1000–2000) раздувает `Planning Time` планировщика.

### Шардирование в PostgreSQL (`postgres_fdw` vs Citus)

- **`postgres_fdw`:** секции объявляются как `FOREIGN TABLE` на удалённых узлах; кросс-шардовые транзакции требуют медленного 2PC.
- **Citus:** `Coordinator Node` планирует и параллелит запросы по `Worker Nodes`. Таблицы делятся на **Distributed Tables** (по `tenant_id` / `company_id`) и **Reference Tables** (малые справочники, реплицируемые на все воркеры для локальных `JOIN`).
- **Риск 2PC:** при падении узла во время `PREPARE TRANSACTION` / `COMMIT PREPARED` кросс-шардовая транзакция удерживает блокировки на остальных воркерах.

## 4. Защита от N+1 и покрывающие индексы в MS SQL Server

**Суть.** Проблема **N+1** возникает, когда после одного запроса списка (1) приложение в цикле делает по отдельному запросу на каждую строку (N). Защита строится на пакетных выборках (`WHERE id IN (...)`), покрывающих индексах (`INCLUDE`) и разделении EF Core (Write) и Dapper (Read).

### Диагностика в MS SQL Server

- Счётчик SQL-команд / XEvents: линейный рост запросов с размером заявки (1 машина — 3 запроса, 30 машин — 90+ запросов).
- `SET STATISTICS IO, TIME ON`: кратный рост `logical reads` и CPU.
- **Actual Execution Plan:** расхождение `Estimated vs Actual rows` (устаревшая статистика или Parameter Sniffing) и операция **`Key Lookup (Clustered)`** — лишний переход из некластерного индекса в кластерный на каждую строку.

### Устранение N+1 и `Key Lookup` (кейс на парк из 30–40 машин)

- **В EF Core:** явный `Include()` / `ThenInclude()`, проекция `Select(...)` в плоский DTO и `AsSplitQuery()` (разделённый SQL-запрос в EF Core — устраняет Cartesian Explosion при нескольких Include, отправляя 2–3 отдельных SELECT) против Cartesian Explosion при нескольких коллекциях `1:N`.
- **В Dapper / T-SQL + покрывающий индекс:**

```sql
-- 1 пакетный запрос вместо цикла из N запросов
SELECT vehicle_id, price, vat, effective_date
FROM vehicle_prices -- под RCSI не блокирует писателей
WHERE vehicle_id IN (SELECT value FROM STRING_SPLIT(@vehicleIds, ','));

-- Покрывающий некластерный индекс устраняет Key Lookup:
CREATE NONCLUSTERED INDEX IX_VehiclePrices_VehicleId_Status
ON dbo.vehicle_prices (vehicle_id, status)
INCLUDE (price, vat, effective_date);
```

### Компромиссы

- **`INCLUDE` замедляет запись:** увеличивается размер индекса и нагрузка на `INSERT`/`UPDATE` при каждом изменении цены.
- **Лимит 2100 параметров в T-SQL:** большой список `IN (@p1, ...)` упадёт — используйте чанки по 500–1000, **TVP (Table-Valued Parameters)** или `STRING_SPLIT`.
- **RCSI:** избавляет читателей от блокировок, но нагружает `tempdb` при частых обновлениях.

## 5. Event Sourcing в MS SQL Server

**Суть.** Вместо перезаписи сущности на месте (`UPDATE`) агрегат хранится как append-only журнал неизменяемых событий. В лизинге это давало юридическую и финансовую аудируемость цен и комплектаций техники на любую секунду в прошлом.

### Схема Event Store + Snapshots и оптимистический append

```sql
CREATE TABLE dbo.catalog_events (
    stream_id UNIQUEIDENTIFIER NOT NULL,
    version INT NOT NULL,
    event_type VARCHAR(128) NOT NULL,
    payload NVARCHAR(MAX) NOT NULL,
    metadata NVARCHAR(MAX) NULL,
    created_at DATETIMEOFFSET NOT NULL DEFAULT SYSDATETIMEOFFSET(),
    CONSTRAINT PK_catalog_events PRIMARY KEY CLUSTERED (stream_id, version)
);

CREATE TABLE dbo.catalog_snapshots (
    stream_id UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
    version INT NOT NULL,
    payload NVARCHAR(MAX) NOT NULL,
    created_at DATETIMEOFFSET NOT NULL DEFAULT SYSDATETIMEOFFSET()
);

-- Оптимистическая запись: составной PK (stream_id, version) не даст записать две версии 6
INSERT INTO dbo.catalog_events (stream_id, version, event_type, payload)
VALUES (@streamId, @expectedVersion + 1, @eventType, @payloadJson);
```

- **Snapshots:** каждые 50–100 событий сохраняется снимок; при гидратации загружается снимок и дочитываются только события с `version > snapshot.version`.
- **CQRS Read Models:** из Event Store события асинхронно уходят в проекции PostgreSQL (доска/каталог) и OpenSearch (поиск), а при подтверждении сделки актуальная цена перепроверяется у владельца каталога.
- **Компромиссы:** eventual consistency витрин, необходимость **Upcasting** (преобразования старых версий JSON-событий v1 → v2 при чтении) и включение RCSI для неблокирующего фонового чтения проекций.

## 6. Как это выглядит в БД (пример строк)

Таблица `dbo.vehicle_prices` (MS SQL Server — покрывающий индекс `INCLUDE (price, vat, effective_date)` против `Key Lookup`):

| vehicle_id | asset_model | status | price | vat | effective_date |
| --- | --- | --- | --- | --- | --- |
| `veh-101` | КАМАЗ-54901 (6×4) | `Active` | `9 450 000.00` | `20%` | `2026-11-15` |
| `veh-102` | SHACMAN X3000 | `Active` | `7 820 000.00` | `20%` | `2026-11-20` |
| `veh-101` | КАМАЗ-54901 (6×4) | `Archived` | `9 100 000.00` | `20%` | `2026-09-01` |

Таблица `dbo.catalog_events` (MS SQL Server Event Store — составной `PRIMARY KEY CLUSTERED (stream_id, version)`):

| stream_id | version | event_type | payload (сокращённо) | created_at |
| --- | --- | --- | --- | --- |
| `veh-101` | `1` | `VehicleRegistered` | `{"model":"КАМАЗ-54901","vin":"XWE…412"}` | `2026-09-01 08:00Z` |
| `veh-101` | `2` | `PriceChanged` | `{"old":9100000,"new":9450000,"currency":"RUB"}` | `2026-11-15 10:30Z` |

## 7. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Persistence.Postgres/EventSourcing/PostgresEventStore.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Persistence.Postgres/EventSourcing/PostgresEventStore.cs) — append-only Event Store в PostgreSQL с оптимистическим контролем версии потока.
- [`backend/libs/ProductsFlow.Persistence.SqlServer/EventSourcing/SqlServerEventStore.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Persistence.SqlServer/EventSourcing/SqlServerEventStore.cs) — Event Store на MS SQL Server с составным ключом `(stream_id, version)` и обработкой конфликтов записи.
- [`backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Products/Queries/GetCheckoutQuotesBatchQueryHandler.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Products/Queries/GetCheckoutQuotesBatchQueryHandler.cs) — пакетное чтение котировок вместо цикла N+1.
- [`backend/libs/ProductsFlow.Persistence.Postgres/Outbox/PostgresOutboxRetentionPruner.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Persistence.Postgres/Outbox/PostgresOutboxRetentionPruner.cs) — контролируемая пакетная очистка Outbox в PostgreSQL для снижения нагрузки на `autovacuum`.
- [`backend/libs/ProductsFlow.Persistence.SqlServer/Outbox/SqlServerOutboxRetentionPruner.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Persistence.SqlServer/Outbox/SqlServerOutboxRetentionPruner.cs) — аналогичная очистка Outbox на MS SQL Server без блокировки всей таблицы.

## 8. Развёрнутый рассказ для интервью (~5 минут)

> **1. Закон Литтла и пул соединений БД (~1 мин).**
> «Первое правило работы с реляционными БД под нагрузкой — никогда не держать открытую SQL-транзакцию во время сетевых походов по HTTP/gRPC. По закону Литтла (`L = λ × W`) при 200 RPS переход длительности транзакции с 3 мс до 150 мс увеличивает число одновременно занятых соединений в 50 раз (с <1 до 30), мгновенно исчерпывая пул `Npgsql` или `SqlConnection`. Поэтому весь внешний I/O мы выносим за границы транзакции (как в 3-фазном Checkout), а публикацию событий перекладываем в Transactional Outbox».
>
> **2. PostgreSQL: MVCC, `VACUUM` и защита от Bloat (~1 мин).**
> «В PostgreSQL механизм MVCC не перезаписывает строки на месте: каждый `UPDATE` и `DELETE` создаёт мёртвые кортежи (dead tuples). Обычный фоновый **`autovacuum`** помечает освободившееся место в Free Space Map для переиспользования, обновляет Visibility Map (без него невозможен быстрый `Index-Only Scan`) и замораживает старые XID, защищая базу от катастрофического **XID Wraparound**. При этом `VACUUM FULL` в проде на горячих таблицах запрещён — он берёт `AccessExclusiveLock` и останавливает весь сервис. Для высокоинтенсивных таблиц вроде Outbox мы либо тюним `autovacuum` и чистим пачками (`PostgresOutboxRetentionPruner.cs`), либо делаем дневное `RANGE`-партиционирование с мгновенным `DROP TABLE`».
>
> **3. Масштабирование PostgreSQL: партиционирование и шардирование (~1 мин).**
> «Важно не путать партиционирование (разбиение большой таблицы внутри **одного** сервера ради pruning, локальных индексов и быстрого удаления старых партиций) с горизонтальным шардированием (распределение данных по **разным** узлам, например через Citus или шардирование на уровне приложения). Шардирование — крайняя мера после оптимизации индексов, CQRS и read-реплик, потому что кросс-шардовые `JOIN` и распределённые транзакции резко усложняют систему».
>
> **4. MS SQL Server: диагностика N+1, RCSI и покрывающие индексы (~1 мин).**
> «В MS SQL Server мы ловили и чинили классический кейс N+1 при расчёте лизингового графика на парк из 30–40 машин: цикл одиночных запросов заменили на один пакетный запрос (`WHERE id IN (...)` / TVP / `STRING_SPLIT` с учётом лимита 2100 параметров, аналогично `GetCheckoutQuotesBatchQueryHandler.cs`). По Actual Execution Plan и `SET STATISTICS IO, TIME ON` увидели `Key Lookup` в кластерный индекс и закрыли его покрывающим некластерным индексом с `INCLUDE (price, vat, effective_date)`. Плюс включили **RCSI**, чтобы читатели не блокировали писателей через версионирование строк в `tempdb`, помня, что RCSI не заменяет оптимистическую проверку записи».
>
> **5. Event Sourcing в MS SQL Server (~1 мин).**
> «Для каталога техники и истории цен, где требовался строгий финансовый аудит на любую дату в прошлом, мы внедрили **Event Sourcing** (`SqlServerEventStore.cs`): append-only таблица событий с кластерным `PK (stream_id, version)`, где уникальность ключа механически гарантирует оптимистический append по `expected_version` (версия корзины — монотонный счётчик для оптимистической проверки, что состав корзины не изменился до Checkout). Чтобы не проигрывать тысячи событий при чтении, каждые 50–100 событий сохраняем **Snapshot**, эволюцию форматов закрываем слоем **Upcasting**, а витрины для поиска и доски кормим асинхронно как CQRS Read Models».

## 9. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `HOT Updates` в PostgreSQL | «Как снизить нагрузку на `VACUUM` при частых `UPDATE` одной и той же строки (например, статусов)?» | Heap-Only Tuples (HOT): не индексировать часто меняемую колонку и задать `fillfactor = 70–80`, чтобы новые версии кортежа помещались в ту же 8 КБ страницу без обновления индексов. |
| `Parameter Sniffing` в MS SQL | «Почему один и тот же запрос в MS SQL вчера летал за 5 мс, а сегодня вдруг стал выполняться 15 секунд?» | Классический Parameter Sniffing: план закэшировался под редкий параметр (1 строка → Nested Loops), а затем пришёл параметр на 500 000 строк. Диагностируем по расхождению Estimated vs Actual rows; лечим `OPTION (RECOMPILE)` для отчётных запросов, `OPTIMIZE FOR UNKNOWN` или свежей статистикой. |
| `pg_repack` | «Как всё-таки вернуть место на диск ОС в PostgreSQL без простоя от `VACUUM FULL`?» | Утилита **`pg_repack`**: создаёт новую чистую копию таблицы онлайн с триггером на дельту и переключает таблицы под мгновенной блокировкой. |
| `PgBouncer` Transaction Pooling | «Какую настройку пулера в `Npgsql` нужно проверить при работе через PgBouncer в режиме `transaction`?» | Совместимость с prepared statements (`No Reset On Close` / поддержка server-side prepared statements в PgBouncer 1.21+ или `Max Auto Prepare = 0`) и отказ от session-level `SET` / `LISTEN/NOTIFY` через transaction-пулер (для `LISTEN` нужно прямое session-соединение). |
| `Event Sourcing` + GDPR | «Как удалить персональные данные пользователя, если Event Store — append-only и неизменяемый?» | Паттерн **Crypto-Shredding**: PII шифруется персональным ключом пользователя из отдельной таблицы; при запросе на удаление ключ уничтожается, и старые события с PII становятся нечитаемым шумом. |
