# MongoDB и NoSQL: BSON, WiredTiger, репликация и шардирование

Конспект о документоориентированных СУБД в архитектуре микросервисов .NET. Внутри разобраны выбор между реляционной БД и MongoDB (Polyglot Persistence), устройство BSON и WiredTiger, атомарный `Upsert`, отказоустойчивость Replica Set (`WriteConcern`, `ReadConcern`, выборы лидера) и горизонтальное масштабирование в Sharded Cluster (выбор Shard Key, Ranged vs Hashed, Jumbo Chunks).

## 1. Реляционные СУБД vs NoSQL (MongoDB)

Реляционные СУБД (PostgreSQL, MS SQL) строятся вокруг строгой схемы, внешних ключей и многострочных ACID-транзакций. Они подходят для финансового ядра, балансов, резервов и Outbox. MongoDB хранит агрегат целиком как иерархический бинарный документ BSON с динамической схемой. Движок гарантирует атомарность в пределах одного документа и избавляет полиморфные каталоги от дорогих `JOIN` и антипаттерна EAV.

| Критерий | Реляционные СУБД (PostgreSQL / MS SQL) | NoSQL (MongoDB / WiredTiger) |
| --- | --- | --- |
| Схема данных | Жёсткая (DDL, миграции Expand & Contract). | Динамическая (Schema-less, полиморфные документы). |
| Единица атомарности | Произвольная группа строк и таблиц (`BEGIN ... COMMIT`). | Один документ (многодокументные транзакции дорогие и ограничены 60 с). |
| Связи | Нативные `JOIN` и Foreign Keys. | Вложение (`Embedding`) или `$lookup`. |
| Масштабирование | Преимущественно вертикальное и Read-реплики, шардирование сложнее. | Горизонтальное шардирование и Replica Sets из коробки. |
| Полиморфизм атрибутов | Антипаттерн EAV или `jsonb`. | Нативный: у каждой категории техники свой набор характеристик. |

### Polyglot Persistence в лизинге и ProductsFlow

- В PostgreSQL и MS SQL лежат оформление договоров, 3-фазный Checkout, Transactional Outbox, инвариант `1 VIN = 1 активная бронь` и Event Store цен.
- В MongoDB хранятся полиморфный каталог техники (у грузовика есть колёсная формула и бак, у экскаватора есть объём ковша, у станка есть напряжение) и денормализованная CQRS Read-модель. Сервис читает карточку целиком по `_id` за 1-2 мс без `JOIN`.

## 2. Внутреннее устройство: BSON, WiredTiger и Upsert

- **BSON (Binary JSON)** хранит типизированные бинарные значения (`Guid`, `Int64`, `Decimal128`, `ISODate`, `ObjectId`) вместе с длиной каждого поля. Движок перепрыгивает вложенные структуры (offset seeking) без полного парсинга документа. MongoDB поддерживает B-Tree индексы по вложенным полям (`specs.engine_power_hp`) и массивам (Multikey Indexes).
- **WiredTiger** использует блокировки на уровне документа (**Document-Level Locking**), поэтому параллельные записи в разные документы одной коллекции не блокируют друг друга.
- По умолчанию **WiredTiger Cache** занимает `50% × (Total RAM - 1 GB)`. На диске данные хранятся сжатыми (Snappy или zlib), а в кэше лежат в распакованном виде.
- **Journal (WAL)** фиксирует изменения каждые 50-100 мс, а чекпоинт на диск проходит раз в 60 с.

> **Главная ошибка:** запускать MongoDB в Kubernetes без явного `--wiredTigerCacheSizeGB` и складывать в документ бесконечно растущие массивы (Unbounded Arrays). При лимите контейнера 4 GiB на 64 GiB ноде WiredTiger забирает память по размеру физической ноды и получает **OOMKilled (Exit 137)**. А бесконечная история цен или аудита внутри документа вызывает постоянное перемещение документа на диске, фрагментацию I/O и падение по лимиту 16 МБ (`BsonMaximumSizeExceededException`). Ограничивайте кэш параметром запуска и выносите бесконечные логи в отдельную коллекцию.

### Атомарные операторы и `Upsert` в C# (`MongoDB.Driver`)

Вместо перезаписи всего документа драйвер позволяет обновлять только нужные поля через атомарные операторы `$set`, `$inc`, `$push` и `$addToSet`:

```csharp
// Ищем документ по бизнес-ключу SKU (по этому полю нужен уникальный индекс)
var filter = Builders<ProductEntity>.Filter.Eq(x => x.Sku, product.Sku);

// Обновляем только изменяемые поля через $set, не перезаписывая весь документ целиком
var update = Builders<ProductEntity>.Update
    .Set(x => x.Title, product.Title)
    .Set(x => x.Price, product.Price)
    // Поле CreatedAtUtc запишется один раз (только при вставке нового документа)
    .SetOnInsert(x => x.CreatedAtUtc, DateTime.UtcNow);

// IsUpsert = true атомарно вставит документ, если SKU ещё не найден, или обновит существующий
await collection.UpdateOneAsync(
    filter,
    update,
    new UpdateOptions { IsUpsert = true },
    ct);
```

## 3. Репликация: Replica Set (High Availability)

**Replica Set** (минимум 3 узла для нечётного кворума) обеспечивает отказоустойчивость. Один узел **Primary** принимает запись и пишет операции в `local.oplog.rs`, а два или больше **Secondary** асинхронно применяют идемпотентные записи из `oplog`. Арбитр без данных в продакшене не рекомендуется.

### Выборы лидера и Failover

- Узлы обмениваются heartbeats каждые 2 с. Если Primary не отвечает дольше 10 с, кластер запускает выборы по Raft-подобному консенсусу.
- Побеждает кандидат с большинством голосов (`majority`) и самым свежим `oplog`. Переключение занимает около 2-5 с.
- При сетевом разделении (Split-Brain) изолированный старый Primary теряет кворум и сам переходит в роль Secondary. Неподтверждённые записи, выполненные с `w: 1`, откатываются в каталог `rollback/`.

### Write Concern, Read Concern и Read Preference

```text
[ .NET Application ]
       │
       ├───────► Write (w: "majority", j: true) ──────► [ Primary ]
       │                                                     │
       │                                                     ▼ (Async oplog sync)
       └───────► Read (ReadPreference: secondaryPreferred) ─► [ Secondary ]
```

- `w: 1` подтверждает запись быстро, но при падении Primary до репликации эти данные теряются.
- `w: "majority"` вместе с `j: true` подтверждает запись только после фиксации в журнале большинства реплик. Это стандарт для критичных данных.
- `ReadConcern: "majority"` защищает от чтения данных, которые ещё могут откатиться при failover.
- `ReadPreference: secondaryPreferred` разгружает чтение на реплики, но допускает **Stale Read** из-за replication lag.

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

- **`mongos`** работает как stateless-роутер и направляет запрос на нужные шарды по карте метаданных.
- **Config Server Replica Set (CSRS)** хранит карту диапазонов и чанков (по умолчанию 64 MB). При потере кворума CSRS текущие чтения и записи продолжают работать по кэшу `mongos`, но миграции чанков и создание коллекций блокируются.
- Каждый шард обязан быть полноценным Replica Set. Фоновый процесс **Balancer** переносит чанки между шардами для выравнивания нагрузки.

### Выбор Shard Key: Ranged vs Hashed и Jumbo Chunks

| Стратегия | Как работает | Плюсы и ловушки |
| --- | --- | --- |
| **Ranged Sharding** (`{ created_at: 1 }`) | Делит данные по естественным диапазонам. | Даёт быстрые диапазонные выборки (Targeted Query). Ловушка Hotspotting: монотонно растущий ключ (`created_at`, `ObjectId`) отправляет 100% вставок на один последний шард, пока остальные простаивают. |
| **Hashed Sharding** (`{ _id: "hashed" }`) | Делит данные по MD5-хешу ключа. | Распределяет запись равномерно по всем шардам. Компромисс: диапазонные запросы превращаются в **Scatter-Gather** (опрос всех шардов и слияние в памяти `mongos`). |

- Низкая кардинальность ключа (например, `status: "Active"`) порождает неделимые **Jumbo Chunks** на сотни мегабайт, которые балансировщик не может перенести.
- Кросс-шардовые транзакции (начиная с MongoDB 4.2) работают поверх 2PC с высоким оверхедом. Лучше проектировать операции так, чтобы они укладывались в один документ или один шард.

## 5. Как это выглядит в коллекции MongoDB (пример документов)

Коллекция `catalog_assets` хранит 3 полиморфных документа с разными наборами характеристик `specs` без EAV и `JOIN`:

| _id | category | vin | specs (полиморфный BSON) | version | updated_at |
| --- | --- | --- | --- | --- | --- |
| `asset_77123` | `CommercialTruck` | `XWE123…412` | `{ axle: "6x4", power_hp: 450, tank_l: 600 }` | `4` | `2026-12-01T10:00Z` |
| `asset_77124` | `Excavator` | `CAT032…889` | `{ bucket_m3: 1.6, reach_m: 9.8, weight_t: 22 }` | `2` | `2026-12-01T11:20Z` |
| `asset_77125` | `CncMachine` | `DMG009…017` | `{ axes: 5, voltage_v: 380, spindle_rpm: 18000 }` | `1` | `2026-12-02T08:45Z` |

## 6. Код в проекте ProductsFlow

- [`backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.ReadModel.MongoDb/MongoInventoryReadModelStore.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.ReadModel.MongoDb/MongoInventoryReadModelStore.cs): CQRS Read-Model на MongoDB с идемпотентным watermark upsert по версии против out-of-order событий.
- [`backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.ReadModel.MongoDb/Documents/InventoryReadDocuments.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.ReadModel.MongoDb/Documents/InventoryReadDocuments.cs): структура денормализованных BSON-документов для быстрого чтения по `_id` без `JOIN`.
- [`backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Infrastructure/Repositories/PostgresInventoryRepository.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Infrastructure/Repositories/PostgresInventoryRepository.cs): канонический Write-store остатков в PostgreSQL (пример Polyglot Persistence в связке с MongoDB Read-Model).

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. Polyglot Persistence: зачем MongoDB рядом с PostgreSQL (~1 мин).**
> «Выбор между реляционной БД и NoSQL всегда зависит от паттерна доступа к данным. Финансовое ядро, резервы остатков или VIN и Outbox требуют строгих многострочных ACID-транзакций, поэтому они остаются в PostgreSQL (`PostgresInventoryRepository.cs`). Полиморфный каталог техники (где у тягача, экскаватора и станка разные наборы характеристик) и денормализованная CQRS Read-Model (`MongoInventoryReadModelStore.cs`) хорошо ложатся на **MongoDB**. Вместо 6 `JOIN` или сложной таблицы EAV сервис читает готовую карточку целиком по `_id` за 1-2 мс».
>
> **2. BSON, WiredTiger и ловушки моделирования (~1 мин).**
> «Под капотом MongoDB хранит бинарный типизированный **BSON** (с нативной поддержкой `Decimal128` для денег и дат) поверх движка **WiredTiger** с блокировками на уровне документа. В эксплуатации и проектировании нужно помнить три ограничения. Во-первых, в Kubernetes обязательно задаём `--wiredTigerCacheSizeGB`, иначе WiredTiger заберёт половину RAM *физической ноды* и поймает `OOMKill 137`. Во-вторых, действует лимит документа **16 МБ**, поэтому бесконечно растущие массивы логов или комментариев выносим в отдельную коллекцию со ссылкой или через Bucket Pattern. В-третьих, встраивание (embedding) применяем только для данных, которые читаются вместе и ограничены по размеру».
>
> **3. Репликация (Replica Set) и гарантии `WriteConcern` и `ReadConcern` (~1 мин).**
> «Отказоустойчивость строится на **Replica Set** минимум из 3 узлов (Primary и 2 Secondary). Нечётное число нужно для кворума выборов лидера без Split-Brain. Если писать с `w: 1`, подтверждение придёт до репликации на Secondary, и при внезапном падении Primary с failover эти данные откатит rollback. Поэтому для важных проекций и документов мы используем `w: "majority"` с `j: true` (запись в журнал WAL), а при чтении задаём `readConcern: "majority"`, чтобы не читать неподтверждённые данные».
>
> **4. Горизонтальное шардирование и выбор Shard Key (~1 мин).**
> «Когда коллекция перерастает один сервер, подключается **Sharded Cluster** (роутер `mongos`, Config Server Replica Set и шарды). Выбор **Shard Key** критичен, потому что менять его на живой базе очень дорого. Монотонный ключ вроде `ObjectId` или `created_at` при Ranged Sharding отправит 100% новых вставок в один последний шард (Write Hotspot). Ключ с низкой кардинальностью вроде `status` или `country` породит неделимые **Jumbo Chunks**. Для равномерного распределения записей берём **Hashed Sharding** или составной ключ `(tenant_id, asset_id)`. При этом учитываем компромисс: запросы без Shard Key превращаются в дорогой **Scatter-Gather** по всем шардам».
>
> **5. Защита CQRS-проекции в MongoDB от гонок (~1 мин).**
> «Read-Model в MongoDB наполняется асинхронно из Kafka, поэтому события могут приходить повторно или не по порядку. В `MongoInventoryReadModelStore.cs` мы решаем эту задачу атомарным условным upsert с фильтром по монотонной версии (`version < incomingVersion`). Устаревшее событие просто не проходит фильтр, а актуальный документ обновляется идемпотентно без дополнительных транзакций».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `MongoDB` транзакции | «Но ведь с MongoDB 4.0 есть многодокументные ACID-транзакции. Почему бы не держать там всё ядро?» | Многодокументные и особенно кросс-шардовые транзакции в MongoDB создают заметный оверхед на WiredTiger и oplog с жёсткими лимитами по времени и размеру. Их используют как исключение, а для реляционного транзакционного ядра PostgreSQL естественнее и быстрее. |
| `Scatter-Gather` | «Как узнать, что запрос в шардированной MongoDB делает Scatter-Gather, а не Targeted Query?» | Проверьте план через `.explain("executionStats")`. При Scatter-Gather в плане появится стадия `SHARD_MERGE` по всем шардам вместо одного `SINGLE_SHARD`. |
| `WiredTiger` + `OOMKill` | «Кроме кэша WiredTiger, что ещё ест RAM в процессе `mongod`?» | Память расходуют кэш ОС (Page Cache для сжатых файлов данных), буферы сортировок (`allowDiskUse`), агрегации и стек каждого активного клиентского соединения (около 1 МБ на коннект, поэтому в драйвере C# нужно настраивать `MaxConnectionPoolSize`). |
| `TTL-индексы` | «Как автоматически удалять старые документы в MongoDB без cron-скриптов?» | Создайте **TTL Index** по полю типа `Date` с параметром `expireAfterSeconds`. Фоновый поток раз в 60 секунд сам удаляет просроченные документы (удобно для сессий, временных логов и кэша). |
| `Multikey Index` | «Можно ли сделать составной индекс сразу по двум полям-массивам в MongoDB?» | Нет. MongoDB запрещает составной индекс по двум параллельным массивам из-за декартова взрыва числа записей в индексе. В таком случае нужно пересмотреть схему документа. |
