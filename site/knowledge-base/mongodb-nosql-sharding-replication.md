# MongoDB и NoSQL: BSON, WiredTiger, репликация и шардирование

Конспект по документоориентированным СУБД в архитектуре микросервисов .NET: когда выбирать реляционную БД, а когда MongoDB (Polyglot Persistence), внутреннее устройство BSON и WiredTiger, атомарный `Upsert`, отказоустойчивость Replica Set (`WriteConcern`/`ReadConcern`, выборы лидера) и горизонтальное масштабирование Sharded Cluster (выбор Shard Key, Ranged vs Hashed, Jumbo Chunks).

## 1. Реляционные СУБД vs NoSQL (MongoDB)

**Суть.** Реляционные СУБД (PostgreSQL, MS SQL) строятся вокруг строгой схемы, внешних ключей и многострочных ACID-транзакций — они безальтернативны для финансового ядра, балансов, резервов и Outbox. MongoDB хранит агрегат целиком как иерархический бинарный документ BSON с динамической схемой, гарантируя атомарность в пределах документа и убирая дорогие `JOIN` и антипаттерн EAV для полиморфных каталогов.

| Критерий | Реляционные СУБД (PostgreSQL / MS SQL) | NoSQL (MongoDB / WiredTiger) |
| --- | --- | --- |
| Схема данных | Жёсткая (DDL, миграции Expand & Contract). | Динамическая (Schema-less / полиморфные документы). |
| Единица атомарности | Произвольная группа строк и таблиц (`BEGIN ... COMMIT`). | Ровно один документ (многодокументные транзакции дорогие, лимит 60 с). |
| Связи | Нативные `JOIN`, Foreign Keys. | Вложение (`Embedding`) или `$lookup`. |
| Масштабирование | Преимущественно вертикальное + Read-реплики; шардирование сложнее. | Горизонтальное шардирование и Replica Sets из коробки. |
| Полиморфизм атрибутов | EAV-антипаттерн или `jsonb`. | Нативно: у каждой категории техники свой набор характеристик. |

### Polyglot Persistence в лизинге и ProductsFlow

- **PostgreSQL / MS SQL:** оформление договоров, 3-фазный Checkout, Transactional Outbox, инвариант `1 VIN = 1 активная бронь`, Event Store цен.
- **MongoDB:** полиморфный каталог техники (у грузовика — колёсная формула и бак, у экскаватора — объём ковша, у станка — напряжение) и денормализованная CQRS Read-модель: карточка целиком читается по `_id` за 1–2 мс без `JOIN`.

## 2. Внутреннее устройство: BSON, WiredTiger и Upsert

- **BSON (Binary JSON):** типизированный бинарный формат (`Guid`, `Int64`, `Decimal128`, `ISODate`, `ObjectId`) с длиной каждого поля — позволяет перепрыгивать вложенные структуры (offset seeking) без полного парсинга. Поддерживаются B-Tree индексы по вложенным полям (`specs.engine_power_hp`) и массивам (Multikey Indexes).
- **WiredTiger:**
  - **Document-Level Locking:** параллельные записи в разные документы одной коллекции не блокируют друг друга.
  - **WiredTiger Cache:** по умолчанию занимает `50% × (Total RAM - 1 GB)`. Данные на диске сжаты (Snappy/zlib), в кэше — распакованы.
  - **Journal (WAL):** коммит в журнал каждые 50–100 мс, чекпоинт на диск раз в 60 с.
  - **OOM в Kubernetes:** если контейнер имеет лимит 4 GiB на 64 GiB ноде, нужно явно задавать `--wiredTigerCacheSizeGB`, иначе контейнер получит **OOMKilled (Exit 137)**.
- **Атомарные операторы и `Upsert` в C# (`MongoDB.Driver`):** вместо перезаписи всего документа используют `$set`, `$inc`, `$push` / `$addToSet`:

```csharp
var filter = Builders<ProductEntity>.Filter.Eq(x => x.Sku, product.Sku);
var update = Builders<ProductEntity>.Update
    .Set(x => x.Title, product.Title)
    .Set(x => x.Price, product.Price)
    .SetOnInsert(x => x.CreatedAtUtc, DateTime.UtcNow);

await collection.UpdateOneAsync(filter, update, new UpdateOptions { IsUpsert = true }, ct);
```

- **Лимит документа 16 МБ (антипаттерн Unbounded Arrays):** нельзя хранить бесконечную историю цен или аудит в массиве внутри документа — это вызывает постоянное перемещение документа на диске (фрагментация I/O) и `BsonMaximumSizeExceededException`. Бесконечные логи выносятся в отдельную коллекцию.

## 3. Репликация: Replica Set (High Availability)

**Суть.** Replica Set (минимум 3 узла для нечётного кворума) обеспечивает отказоустойчивость: 1 **Primary** принимает запись и пишет в `local.oplog.rs`, а 2+ **Secondary** асинхронно применяют идемпотентные записи из `oplog`. Арбитр без данных в продакшене не рекомендуется.

### Выборы лидера и Failover

- Heartbeats каждые 2 с; при недоступности Primary > 10 с запускаются выборы (Raft-like консенсус).
- Побеждает кандидат с большинством голосов (`majority`) и наиболее свежим `oplog`. Переключение занимает ~2–5 с.
- При сетевом разделении (Split-Brain) изолированный старый Primary теряет кворум и сам разжалуется в Secondary; неподтверждённые записи с `w: 1` откатываются в `rollback/`.

### Write Concern, Read Concern и Read Preference

```text
[ .NET Application ]
       │
       ├───────► Write (w: "majority", j: true) ──────► [ Primary ]
       │                                                     │
       │                                                     ▼ (Async oplog sync)
       └───────► Read (ReadPreference: secondaryPreferred) ─► [ Secondary ]
```

- `w: 1` — быстро, но при падении Primary до репликации данные теряются.
- `w: "majority"` + `j: true` — запись подтверждается только после фиксации в журнале большинства реплик (стандарт для критичных данных).
- `ReadConcern: "majority"` — защита от чтения данных, которые ещё могут откатиться при failover.
- `ReadPreference: secondaryPreferred` — разгрузка чтения на реплики ценой возможного **Stale Read** из-за replication lag.

## 4. Шардирование: Sharded Cluster (горизонтальное масштабирование)

```text
                        [ .NET App / API ]
                                 │
                                 ▼
                        ┌─────────────────┐
                        │     mongos      │ (Stateless L7-роутер)
                        └────────┬────────┘
                                 │
                ┌────────────────┴────────────────┐
                ▼                                 ▼
       ┌─────────────────┐               ┌─────────────────┐
       │   Shard 1 (RS)  │               │   Shard 2 (RS)  │
       │ [Pri]-[Sec]-[Sec]│               │ [Pri]-[Sec]-[Sec]│
       └─────────────────┘               └─────────────────┘
                ▲                                 ▲
                └────────────────┬────────────────┘
                                 │ (Метаданные / Чанки)
                        ┌────────┴────────┐
                        │ Config DB (CSRS)│ (Replica Set метаданных)
                        └─────────────────┘
```

- **`mongos`:** stateless-роутер запросов — направляет запрос на нужные шарды по метаданным.
- **Config Server Replica Set (CSRS):** хранит карту диапазонов и чанков (по умолчанию 64 MB). При потере кворума CSRS текущие чтения/записи работают по кэшу `mongos`, но миграции чанков и создание коллекций блокируются.
- **Shards:** каждый шард обязан быть полноценным Replica Set. **Balancer** в фоне переносит чанки для выравнивания нагрузки.

### Выбор Shard Key: Ranged vs Hashed и Jumbo Chunks

| Стратегия | Как работает | Плюсы и ловушки |
| --- | --- | --- |
| **Ranged Sharding** (`{ created_at: 1 }`) | Делит данные по естественным диапазонам. | Быстрые диапазонные выборки (Targeted Query). **Ловушка Hotspotting:** монотонно растущий ключ (`created_at`, `ObjectId`) отправляет **100% вставок на один последний шард**, пока остальные простаивают. |
| **Hashed Sharding** (`{ _id: "hashed" }`) | Делит по MD5-хешу ключа. | Идеально равномерная запись по всем шардам. **Компромисс:** диапазонные запросы превращаются в **Scatter-Gather** (опрос всех шардов и слияние в памяти `mongos`). |

- **Jumbo Chunks:** низкая кардинальность ключа (например, `status: "Active"`) создаёт неразделимый чанк на сотни мегабайт, который балансировщик не может перенести.
- **Кросс-шардовые транзакции (MongoDB 4.2+):** работают поверх 2PC с высоким оверхедом — лучше проектировать операции в пределах одного документа/шарда.

## 5. Как это выглядит в коллекции MongoDB (пример документов)

Коллекция `catalog_assets` (3 полиморфных документа — разные наборы характеристик `specs` без EAV и `JOIN`):

| _id | category | vin | specs (полиморфный BSON) | version | updated_at |
| --- | --- | --- | --- | --- | --- |
| `asset_77123` | `CommercialTruck` | `XWE123…412` | `{ axle: "6x4", power_hp: 450, tank_l: 600 }` | `4` | `2026-12-01T10:00Z` |
| `asset_77124` | `Excavator` | `CAT032…889` | `{ bucket_m3: 1.6, reach_m: 9.8, weight_t: 22 }` | `2` | `2026-12-01T11:20Z` |
| `asset_77125` | `CncMachine` | `DMG009…017` | `{ axes: 5, voltage_v: 380, spindle_rpm: 18000 }` | `1` | `2026-12-02T08:45Z` |

## 6. Код в проекте ProductsFlow

- [`backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.ReadModel.MongoDb/MongoInventoryReadModelStore.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.ReadModel.MongoDb/MongoInventoryReadModelStore.cs) — CQRS Read-Model на MongoDB с идемпотентным watermark upsert по версии против out-of-order событий.
- [`backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.ReadModel.MongoDb/Documents/InventoryReadDocuments.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.ReadModel.MongoDb/Documents/InventoryReadDocuments.cs) — структура денормализованных BSON-документов для быстрого чтения по `_id` без `JOIN`.
- [`backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Infrastructure/Repositories/PostgresInventoryRepository.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Infrastructure/Repositories/PostgresInventoryRepository.cs) — канонический Write-store остатков в PostgreSQL (пример Polyglot Persistence в связке с MongoDB Read-Model).

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. Polyglot Persistence: зачем MongoDB рядом с PostgreSQL (~1 мин).**
> «Я никогда не выбираю NoSQL «потому что модно» — всегда отталкиваюсь от паттерна доступа к данным. Финансовое ядро, резервы остатков/VIN и Outbox требуют строгих многострочных ACID-транзакций и остаются в PostgreSQL (`PostgresInventoryRepository.cs`). А вот полиморфный каталог техники (где у тягача, экскаватора и станка совершенно разные наборы технических характеристик) или денормализованная CQRS Read-Model (`MongoInventoryReadModelStore.cs`) идеально ложатся на **MongoDB**: вместо 6 `JOIN` или нечитаемой таблицы EAV мы читаем готовую карточку целиком по `_id` за 1–2 мс».
>
> **2. BSON, WiredTiger и ловушки моделирования (~1 мин).**
> «Под капотом MongoDB хранит бинарный типизированный **BSON** (с нативной поддержкой `Decimal128` для денег и дат) поверх движка **WiredTiger** с блокировками на уровне документа. В эксплуатации и проектировании держим три железных правила: 1) в Kubernetes обязательно ограничиваем `--wiredTigerCacheSizeGB`, иначе WiredTiger по умолчанию заберёт половину RAM *физической ноды* и поймает `OOMKill 137`; 2) помним про жёсткий лимит документа **16 МБ** — никаких бесконечно растущих массивов логов или комментариев внутри документа (выносим в отдельную коллекцию со ссылкой или Bucket Pattern); 3) проектируем встраивание (embedding) под то, что читается вместе и ограничено по размеру».
>
> **3. Репликация (Replica Set) и гарантии `WriteConcern` / `ReadConcern` (~1 мин).**
> «Отказоустойчивость строится на **Replica Set** минимум из 3 узлов (Primary + 2 Secondary, всегда нечётное число для кворума выборов лидера без Split-Brain). Если писать с `w: 1`, подтверждение придёт до репликации на Secondary — при внезапном падении Primary и failover эти данные будут откачены (rollback). Поэтому для важных проекций и документов стандарт — `w: "majority"` + `j: true` (запись в журнал WAL), а при чтении — `readConcern: "majority"`, чтобы не прочитать неподтверждённые «грязные» данные».
>
> **4. Горизонтальное шардирование и выбор Shard Key (~1 мин).**
> «Когда коллекция перерастает один сервер, включается **Sharded Cluster** (`mongos` роутер + Config Server Replica Set + шарды). Выбор **Shard Key** — самое ответственное решение (поменять его на живой базе очень дорого). Главные ловушки: монотонный ключ вроде `ObjectId` или `created_at` при Ranged Sharding загонит 100% новых вставок в один последний шард (Write Hotspot); а ключ с низкой кардинальностью вроде `status` или `country` породит неделимые **Jumbo Chunks**. Поэтому для равномерного распределения записей берём **Hashed Sharding** или составной ключ `(tenant_id, asset_id)`, осознавая компромисс: запросы без Shard Key превращаются в дорогой **Scatter-Gather** по всем шардам».
>
> **5. Защита CQRS-проекции в MongoDB от гонок (~1 мин).**
> «Поскольку Read-Model в MongoDB наполняется асинхронно из Kafka, события могут приходить повторно или не по порядку. В `MongoInventoryReadModelStore.cs` мы решаем это атомарным условным upsert с фильтром по монотонной версии (`version < incomingVersion`): устаревшее событие просто не пройдёт фильтр, а актуальный документ обновится идемпотентно без дополнительных транзакций».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `MongoDB` транзакции | «Но ведь с MongoDB 4.0 есть многодокументные ACID-транзакции — почему бы не держать там всё ядро?» | Многодокументные (и особенно кросс-шардовые) транзакции в MongoDB имеют заметный оверхед на WiredTiger и oplog (ограничение по времени/размеру) — их используют как исключение, а для реляционного транзакционного ядра PostgreSQL естественнее и быстрее. |
| `Scatter-Gather` | «Как узнать, что запрос в шардированной MongoDB делает Scatter-Gather, а не Targeted Query?» | Через `.explain("executionStats")`: в плане будет стадия `SHARD_MERGE` по всем шардам вместо одного `SINGLE_SHARD`. |
| `WiredTiger` + `OOMKill` | «Кроме кэша WiredTiger, что ещё ест RAM в процессе `mongod`?» | Кэш операционной системы (Page Cache для сжатых файлов данных), рабочие буферы сортировок (`allowDiskUse`), агрегаций и стек на каждое активное клиентское соединение (~1 МБ на коннект — важно настраивать `MaxConnectionPoolSize` в драйвере C#!). |
| `TTL-индексы` | «Как автоматически удалять старые документы в MongoDB без cron-скриптов?» | Создать **TTL Index** по полю типа `Date` (`expireAfterSeconds`): фоновый поток раз в 60 секунд сам удаляет просроченные документы (отлично для сессий, временных логов и кэша). |
| `Multikey Index` | «Можно ли сделать составной индекс сразу по двум полям-массивам в MongoDB?» | Нет! MongoDB запрещает индекс по двум параллельным массивам из-за декартова взрыва числа записей в индексе — нужно пересмотреть схему документа. |
