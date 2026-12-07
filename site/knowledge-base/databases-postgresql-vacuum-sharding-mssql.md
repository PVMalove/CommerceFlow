# Реляционные БД: PostgreSQL (`VACUUM`, партиции, пул) и MS SQL Server (N+1, `INCLUDE`, Event Sourcing)

Конспект об эксплуатации и оптимизации реляционных СУБД под высокой нагрузкой. Внутри разобраны влияние сетевого I/O внутри SQL-транзакции на пул соединений по закону Литтла, работа `VACUUM` и защита от bloat в PostgreSQL, отличие партиционирования от шардирования, устранение N+1 и `Key Lookup` в MS SQL Server, а также реализация Event Sourcing в MS SQL.

## 1. Почему сетевой I/O внутри SQL-транзакции убивает пул соединений

Закон Литтла связывает среднее число занятых соединений пула `L` со скоростью потока `λ` (RPS) и временем удержания соединения `W`:

```text
L = λ × W
```

> **Главная ошибка:** вызывать внешние HTTP или gRPC сервисы внутри открытой SQL-транзакции. Даже небольшое замедление внешнего API умножает число занятых соединений в десятки раз, исчерпывает пул (`ConnectionTimeout`), держит строковые блокировки и мешает `VACUUM` очищать базу. Фиксируйте данные в короткой локальной транзакции (2-3 мс), освобождайте соединение и выполняйте сетевой вызов уже за пределами транзакции через Outbox.

### Пример в цифрах при нагрузке 200 RPS

| Сценарий | Длительность транзакции `W` | Занятых соединений `L = 200 × W` | Состояние пула на 20-30 соединений |
| --- | --- | --- | --- |
| Чистая локальная транзакция (`INSERT deals` + `INSERT outbox`) | 3 мс (`0.003 с`) | `0.6` (~1 соединение) | Загружен на 5%. |
| Внутрь транзакции вставлен внешний HTTP/gRPC вызов | 150 мс (`0.15 с`) | `30` соединений | Забит на 100%, начинаются очереди. |
| Внешний сервис моргнул до 1 секунды | 1000 мс (`1.0 с`) | `200` соединений | Мгновенное исчерпание пула (`ConnectionTimeout`). |

### Что происходит физически внутри .NET и PostgreSQL

- В .NET (Npgsql и EF Core) запросы встают в очередь пула и через `ConnectionTimeout` (15 с) падают с ошибкой `NpgsqlException: The connection pool has been exhausted`.
- В PostgreSQL каждое соединение работает как отдельный процесс ОС (`idle in transaction`). Такой процесс удерживает память и строковые блокировки (например, от `UPDATE` или `FOR UPDATE`) все 150-1000 мс.
- Самый старый открытый `xmin` (системный ID транзакции создания версии строки в PostgreSQL: используется как бесплатный токен оптимистической блокировки `IsRowVersion`) не даёт `VACUUM` удалять мёртвые кортежи во всей базе. Из-за этого растёт Table Bloat.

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

В механизме MVCC операции `UPDATE` и `DELETE` не стирают строки физически, а помечают их номером транзакции `xmax`. Когда завершаются все транзакции, которые ещё видят старые версии, эти строки становятся **мёртвыми кортежами (dead tuples)**.

`VACUUM` выполняет три задачи:
- освобождает место внутри страниц для новых вставок и обновляет **Free Space Map (FSM)**,
- обновляет **Visibility Map (VM)**, без которой не работает быстрый `Index-Only Scan`,
- предотвращает переполнение 32-битного счётчика транзакций (**Transaction ID Wraparound**, лимит около 2.1 млрд) через операцию **Freeze** (`FrozenTransactionId`).

### Стандартный `VACUUM` vs `VACUUM FULL`

| Критерий | Стандартный `VACUUM` / `autovacuum` | `VACUUM FULL` |
| --- | --- | --- |
| Блокировка | `ShareUpdateExclusiveLock`: не блокирует `SELECT`, `INSERT`, `UPDATE` и `DELETE`. | `AccessExclusiveLock`: полностью блокирует таблицу даже на чтение. |
| Возврат места ОС | Не уменьшает файл на диске, а помечает место свободным внутри страниц (FSM). | Переписывает таблицу в новый файл без пустот и возвращает место ОС. |
| Ресурсы и прод | Плавно работает в фоне (`vacuum_cost_limit`) и безопасен под нагрузкой. | Требует свободное место размером с таблицу и загружает I/O на 100%. В проде под нагрузкой запрещён (вместо него применяют `pg_repack`). |

### Кейс Outbox и защита от bloat

При потоке 500 000 сообщений в сутки и ежедневном `DELETE` таблица `outbox_messages` (таблица исходящих сообщений Outbox: почтовая метафора Outbox/Inbox задаёт направление потока и гарантию доставки) разрослась с 200 МБ до 40-45 ГБ при 5 000 живых строк.

Чтобы остановить рост bloat в горячих таблицах, применяют три меры:

- Настраивают агрессивный `autovacuum` на конкретную таблицу:

```sql
ALTER TABLE outbox_messages SET (
    -- Запускаем autovacuum при 5% мёртвых строк вместо дефолтных 20%,
    -- чтобы не копить миллионы dead tuples между проходами
    autovacuum_vacuum_scale_factor = 0.05,
    -- Повышаем бюджет I/O для фоновой очистки горячей таблицы,
    -- чтобы autovacuum успевал за потоком обновлений
    autovacuum_vacuum_cost_limit = 1000
);
```

- Ограничивают время жизни долгих транзакций через `idle_in_transaction_session_timeout` (например, 30 с) и `statement_timeout`. Без этих лимитов зависшая транзакция держит `backend_xmin` и тормозит очистку всей базы.
- Вводят партиционирование по дате и удаляют старые секции командой `DROP TABLE` вместо `DELETE`.

## 3. Партиционирование и шардирование в PostgreSQL

**Партиционирование** делит одну таблицу на физические секции *внутри одного инстанса*. Оно ускоряет выборки через **Partition Pruning** и заменяет тяжёлый `DELETE` на мгновенный `DROP TABLE`.

**Шардирование** распределяет данные *между несколькими независимыми серверами* (через Citus или `postgres_fdw`). Его вводят ради горизонтального масштабирования CPU, RAM и диска.

### Декларативное партиционирование (`RANGE`, `LIST`, `HASH`)

```sql
CREATE TABLE outbox_messages (
    -- Уникальный идентификатор исходящего сообщения
    id UUID NOT NULL,
    -- Ключ партиционирования по времени создания записи
    created_at TIMESTAMPTZ NOT NULL,
    -- Имя типа события для маршрутизации в брокер
    event_type VARCHAR(128) NOT NULL,
    -- Тело события в бинарном JSON-формате PostgreSQL
    payload JSONB NOT NULL,
    -- Ключ партиционирования ОБЯЗАН входить в PRIMARY KEY или UNIQUE индекс
    PRIMARY KEY (id, created_at)
) PARTITION BY RANGE (created_at);

-- Секция за ноябрь 2026 года со своими компактными локальными индексами
CREATE TABLE outbox_messages_2026_11 PARTITION OF outbox_messages
    FOR VALUES FROM ('2026-11-01 00:00:00+00') TO ('2026-12-01 00:00:00+00');

-- Секция за декабрь 2026 года
CREATE TABLE outbox_messages_2026_12 PARTITION OF outbox_messages
    FOR VALUES FROM ('2026-12-01 00:00:00+00') TO ('2027-01-01 00:00:00+00');

-- Мгновенная очистка всей старой секции за 1 мс без dead tuples, bloat и нагрузки на VACUUM
DROP TABLE outbox_messages_2026_11;
```

- У каждой секции свой компактный B-Tree индекс (он легче помещается в `shared_buffers`), свой изолированный `VACUUM`, а планировщик отсекает лишние секции через static и dynamic Partition Pruning.
- В PostgreSQL нет глобальных уникальных индексов, поэтому ключ партиционирования обязан входить в `PRIMARY KEY` и `UNIQUE`. Избыточное число партиций (более 1000-2000) увеличивает `Planning Time` планировщика.

### Шардирование в PostgreSQL (`postgres_fdw` vs Citus)

- При подходе `postgres_fdw` секции объявляют как `FOREIGN TABLE` на удалённых узлах. Кросс-шардовые транзакции здесь требуют медленного 2PC.
- В **Citus** узел `Coordinator Node` планирует и параллелит запросы по `Worker Nodes`. Таблицы делятся на **Distributed Tables** (распределяются по `tenant_id` или `company_id`) и **Reference Tables** (малые справочники, которые реплицируются на все воркеры ради локальных `JOIN`).
- Главный риск 2PC состоит в том, что при падении узла во время `PREPARE TRANSACTION` или `COMMIT PREPARED` кросс-шардовая транзакция удерживает блокировки на остальных воркерах.

## 4. Защита от N+1 и покрывающие индексы в MS SQL Server

Проблема **N+1** возникает, когда приложение выполняет один запрос списка (1), а затем в цикле отправляет по отдельному запросу на каждую строку (N). Защита строится на пакетных выборках (`WHERE id IN (...)`), покрывающих индексах (`INCLUDE`) и разделении EF Core (Write) и Dapper (Read).

### Диагностика в MS SQL Server

- Счётчик SQL-команд и XEvents показывают линейный рост числа запросов от размера заявки (1 машина даёт 3 запроса, 30 машин дают 90+ запросов).
- Команда `SET STATISTICS IO, TIME ON` выявляет кратный рост `logical reads` и потребления CPU.
- **Actual Execution Plan** показывает расхождение `Estimated vs Actual rows` (признак устаревшей статистики или Parameter Sniffing) и оператор **`Key Lookup (Clustered)`**, который делает лишний переход из некластерного индекса в кластерный на каждую строку.

### Устранение N+1 и `Key Lookup` (кейс на парк из 30-40 машин)

- В EF Core используют явные `Include()` и `ThenInclude()`, проекцию `Select(...)` в плоский DTO и `AsSplitQuery()` (разделённый SQL-запрос в EF Core: устраняет Cartesian Explosion при нескольких `Include`, отправляя 2-3 отдельных `SELECT`) для нескольких коллекций `1:N`.
- В Dapper и T-SQL цикл заменяют пакетным запросом и добавляют покрывающий индекс:

```sql
-- 1 пакетный запрос вместо цикла из N одиночных запросов по каждой машине
SELECT vehicle_id, price, vat, effective_date
FROM vehicle_prices -- при включённом RCSI чтение не блокирует писателей
WHERE vehicle_id IN (
    -- Передаём список ID строкой (или через TVP), чтобы не упереться в лимит 2100 параметров
    SELECT value FROM STRING_SPLIT(@vehicleIds, ',')
);

-- Покрывающий некластерный индекс: все нужные SELECT-колонки лежат на листовом уровне,
-- поэтому SQL Server читает данные прямо из индекса без дорогого Key Lookup в кластерный индекс
CREATE NONCLUSTERED INDEX IX_VehiclePrices_VehicleId_Status
ON dbo.vehicle_prices (vehicle_id, status) -- ключевые колонки для быстрого поиска (Seek)
INCLUDE (price, vat, effective_date);      -- дополнительные поля, хранимые только в листьях
```

### Компромиссы

- Покрывающий `INCLUDE` увеличивает размер индекса и замедляет операции `INSERT` и `UPDATE` при каждом изменении цены.
- T-SQL ограничивает число параметров 2100 на запрос, поэтому большой `IN (@p1, ...)` упадёт. Используйте чанки по 500-1000 элементов, **TVP (Table-Valued Parameters)** или `STRING_SPLIT`.
- Режим **RCSI** избавляет читателей от блокировок, но создаёт дополнительную нагрузку на `tempdb` при частых обновлениях строк.

## 5. Event Sourcing в MS SQL Server

Вместо перезаписи сущности на месте (`UPDATE`) Event Sourcing хранит агрегат как append-only журнал неизменяемых событий. В лизинге такой журнал обеспечивал юридический и финансовый аудит цен и комплектаций техники на любую секунду в прошлом.

### Схема Event Store, Snapshots и оптимистический append

```sql
-- Основной append-only журнал событий каталога
CREATE TABLE dbo.catalog_events (
    -- Идентификатор агрегата (потока событий одной единицы техники)
    stream_id UNIQUEIDENTIFIER NOT NULL,
    -- Монотонно растущий номер события внутри потока (1, 2, 3...)
    version INT NOT NULL,
    -- Имя типа доменного события ('VehicleRegistered', 'PriceChanged')
    event_type VARCHAR(128) NOT NULL,
    -- Сериализованное тело события в JSON
    payload NVARCHAR(MAX) NOT NULL,
    -- Метаданные аудита (correlation_id, subject_id инициатора и т.д.)
    metadata NVARCHAR(MAX) NULL,
    -- Временная метка фиксации события с часовым поясом
    created_at DATETIMEOFFSET NOT NULL DEFAULT SYSDATETIMEOFFSET(),
    -- Кластерный составной PK раскладывает события одного потока рядом на диске
    -- и механически запрещает двум потокам записать одинаковую версию
    CONSTRAINT PK_catalog_events PRIMARY KEY CLUSTERED (stream_id, version)
);

-- Таблица снимков (Snapshots) для быстрой гидратации длинных потоков
CREATE TABLE dbo.catalog_snapshots (
    stream_id UNIQUEIDENTIFIER NOT NULL PRIMARY KEY,
    -- Версия потока, на момент которой собран снимок
    version INT NOT NULL,
    -- Сериализованное состояние агрегата на эту версию
    payload NVARCHAR(MAX) NOT NULL,
    created_at DATETIMEOFFSET NOT NULL DEFAULT SYSDATETIMEOFFSET()
);

-- Оптимистическая запись: составной PK (stream_id, version) отклонит конкурентную вставку
-- второй записи с тем же номером версии (@expectedVersion + 1) ошибкой нарушения уникальности
INSERT INTO dbo.catalog_events (stream_id, version, event_type, payload)
VALUES (@streamId, @expectedVersion + 1, @eventType, @payloadJson);
```

- Каждые 50-100 событий сервис сохраняет снимок (**Snapshot**). При гидратации агрегата код загружает снимок и дочитывает только события с `version > snapshot.version`.
- Из Event Store события асинхронно поступают в CQRS Read Models: в PostgreSQL для доски и каталога и в OpenSearch для поиска. При подтверждении сделки сервис перепроверяет актуальную цену у владельца каталога.
- Главные компромиссы Event Sourcing: eventual consistency витрин, необходимость слоя **Upcasting** (преобразования старых версий JSON-событий из v1 в v2 при чтении) и включение RCSI, чтобы фоновое чтение проекций не блокировало запись.

## 6. Как это выглядит в БД (пример строк)

Таблица `dbo.vehicle_prices` в MS SQL Server (покрывающий индекс `INCLUDE (price, vat, effective_date)` убирает `Key Lookup`):

| vehicle_id | asset_model | status | price | vat | effective_date |
| --- | --- | --- | --- | --- | --- |
| `veh-101` | КАМАЗ-54901 (6×4) | `Active` | `9 450 000.00` | `20%` | `2026-11-15` |
| `veh-102` | SHACMAN X3000 | `Active` | `7 820 000.00` | `20%` | `2026-11-20` |
| `veh-101` | КАМАЗ-54901 (6×4) | `Archived` | `9 100 000.00` | `20%` | `2026-09-01` |

Таблица `dbo.catalog_events` в MS SQL Server Event Store (составной `PRIMARY KEY CLUSTERED (stream_id, version)`):

| stream_id | version | event_type | payload (сокращённо) | created_at |
| --- | --- | --- | --- | --- |
| `veh-101` | `1` | `VehicleRegistered` | `{"model":"КАМАЗ-54901","vin":"XWE…412"}` | `2026-09-01 08:00Z` |
| `veh-101` | `2` | `PriceChanged` | `{"old":9100000,"new":9450000,"currency":"RUB"}` | `2026-11-15 10:30Z` |

## 7. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Persistence.Postgres/EventSourcing/PostgresEventStore.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Persistence.Postgres/EventSourcing/PostgresEventStore.cs): append-only Event Store в PostgreSQL с оптимистическим контролем версии потока.
- [`backend/libs/ProductsFlow.Persistence.SqlServer/EventSourcing/SqlServerEventStore.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Persistence.SqlServer/EventSourcing/SqlServerEventStore.cs): Event Store на MS SQL Server с составным ключом `(stream_id, version)` и обработкой конфликтов записи.
- [`backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Products/Queries/GetCheckoutQuotesBatchQueryHandler.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Products/Queries/GetCheckoutQuotesBatchQueryHandler.cs): пакетное чтение котировок вместо цикла N+1.
- [`backend/libs/ProductsFlow.Persistence.Postgres/Outbox/PostgresOutboxRetentionPruner.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Persistence.Postgres/Outbox/PostgresOutboxRetentionPruner.cs): контролируемая пакетная очистка Outbox в PostgreSQL для снижения нагрузки на `autovacuum`.
- [`backend/libs/ProductsFlow.Persistence.SqlServer/Outbox/SqlServerOutboxRetentionPruner.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Persistence.SqlServer/Outbox/SqlServerOutboxRetentionPruner.cs): аналогичная очистка Outbox на MS SQL Server без блокировки всей таблицы.

## 8. Развёрнутый рассказ для интервью (~5 минут)

> **1. Закон Литтла и пул соединений БД (~1 мин).**
> «Первое правило работы с реляционными БД под нагрузкой: никогда не держите открытую SQL-транзакцию во время сетевых походов по HTTP или gRPC. По закону Литтла (`L = λ × W`) при 200 RPS рост длительности транзакции с 3 мс до 150 мс увеличивает число одновременно занятых соединений в 50 раз (с менее 1 до 30) и исчерпывает пул `Npgsql` или `SqlConnection`. Поэтому весь внешний I/O мы выносим за границы транзакции (как в 3-фазном Checkout), а публикацию событий перекладываем в Transactional Outbox».
>
> **2. PostgreSQL: MVCC, `VACUUM` и защита от Bloat (~1 мин).**
> «В PostgreSQL механизм MVCC не перезаписывает строки на месте. Каждый `UPDATE` и `DELETE` создаёт мёртвые кортежи (dead tuples). Фоновый **`autovacuum`** помечает освободившееся место в Free Space Map для переиспользования, обновляет Visibility Map (без него не работает быстрый `Index-Only Scan`) и замораживает старые XID, защищая базу от **XID Wraparound**. При этом `VACUUM FULL` в проде на горячих таблицах запрещён, потому что он берёт `AccessExclusiveLock` и останавливает сервис. Для высокоинтенсивных таблиц вроде Outbox мы тюним `autovacuum` и чистим строки пачками (`PostgresOutboxRetentionPruner.cs`), либо вводим дневное `RANGE`-партиционирование с мгновенным `DROP TABLE`».
>
> **3. Масштабирование PostgreSQL: партиционирование и шардирование (~1 мин).**
> «Важно различать партиционирование и горизонтальное шардирование. Партиционирование разбивает большую таблицу внутри **одного** сервера ради Partition Pruning, локальных индексов и быстрого удаления старых секций. Шардирование распределяет данные по **разным** узлам (например, через Citus или на уровне приложения). К шардированию переходим только после оптимизации индексов, CQRS и read-реплик, так как кросс-шардовые `JOIN` и распределённые транзакции резко усложняют систему».
>
> **4. MS SQL Server: диагностика N+1, RCSI и покрывающие индексы (~1 мин).**
> «В MS SQL Server мы нашли и устранили N+1 при расчёте лизингового графика на парк из 30-40 машин. Цикл одиночных запросов заменили на один пакетный запрос (`WHERE id IN (...)`, TVP или `STRING_SPLIT` с учётом лимита 2100 параметров, как в `GetCheckoutQuotesBatchQueryHandler.cs`). По Actual Execution Plan и `SET STATISTICS IO, TIME ON` увидели `Key Lookup` в кластерный индекс и закрыли его покрывающим некластерным индексом с `INCLUDE (price, vat, effective_date)`. Дополнительно включили **RCSI**, чтобы читатели не блокировали писателей через версионирование строк в `tempdb`, учитывая, что RCSI не заменяет оптимистическую проверку записи».
>
> **5. Event Sourcing в MS SQL Server (~1 мин).**
> «Для каталога техники и истории цен, где требовался строгий финансовый аудит на любую дату в прошлом, мы внедрили **Event Sourcing** (`SqlServerEventStore.cs`). Это append-only таблица событий с кластерным `PK (stream_id, version)`, где уникальность ключа механически гарантирует оптимистический append по `expected_version` (версия корзины или потока: монотонный счётчик для оптимистической проверки, что состояние не изменилось до записи). Чтобы не проигрывать тысячи событий при чтении, каждые 50-100 событий сохраняем **Snapshot**, эволюцию форматов закрываем слоем **Upcasting**, а витрины для поиска и доски кормим асинхронно как CQRS Read Models».

## 9. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `HOT Updates` в PostgreSQL | «Как снизить нагрузку на `VACUUM` при частых `UPDATE` одной и той же строки (например, статусов)?» | Используйте Heap-Only Tuples (HOT). Не индексируйте часто меняемую колонку и задайте `fillfactor = 70-80`, чтобы новые версии кортежа помещались в ту же 8 КБ страницу без обновления индексов. |
| `Parameter Sniffing` в MS SQL | «Почему один и тот же запрос в MS SQL вчера летал за 5 мс, а сегодня стал выполняться 15 секунд?» | Это Parameter Sniffing: план закэшировался под редкий параметр (1 строка и Nested Loops), а затем пришёл параметр на 500 000 строк. Диагностируем по расхождению Estimated vs Actual rows. Лечим с помощью `OPTION (RECOMPILE)` для отчётных запросов, `OPTIMIZE FOR UNKNOWN` или обновления статистики. |
| `pg_repack` | «Как всё-таки вернуть место на диск ОС в PostgreSQL без простоя от `VACUUM FULL`?» | Используйте утилиту **`pg_repack`**. Она создаёт новую чистую копию таблицы онлайн с триггером на дельту и переключает таблицы под мгновенной блокировкой. |
| `PgBouncer` Transaction Pooling | «Какую настройку пулера в `Npgsql` нужно проверить при работе через PgBouncer в режиме `transaction`?» | Проверьте совместимость с prepared statements (`No Reset On Close`, поддержку server-side prepared statements в PgBouncer 1.21+ или `Max Auto Prepare = 0`). Откажитесь от session-level `SET` и `LISTEN/NOTIFY` через transaction-пулер, так как для `LISTEN` нужно прямое session-соединение. |
| `Event Sourcing` + GDPR | «Как удалить персональные данные пользователя, если Event Store неизменяемый (append-only)?» | Примените паттерн **Crypto-Shredding**. Шифруйте PII персональным ключом пользователя из отдельной таблицы. При запросе на удаление уничтожьте ключ, и старые события с PII станут нечитаемыми. |
