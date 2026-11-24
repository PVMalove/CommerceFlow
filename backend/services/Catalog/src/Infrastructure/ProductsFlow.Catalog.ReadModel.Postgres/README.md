# ProductsFlow.Catalog.ReadModel.Postgres — Памятка слоя

Выделенный инфраструктурный адаптер **кросс-сервисной PostgreSQL Read-Model БД** (`catalog_product_cards`), реализующий интерфейсы `ICatalogProductCardReader` и `ICatalogProductCardProjector` из `Catalog.Application`.

Это микросервисный аналог материализованной SQL-вьюшки (`CREATE VIEW`) монолита: в одной денормализованной базе PostgreSQL асинхронно собираются данные сразу из **4 независимых микросервисов** (`Catalog` + `Identity` + `Inventory` + `Order`). Публичная витрина (`GetProductCard`, `ListProductCards`) обслуживается за **1 локальный SQL-запрос с 0 синхронных HTTP-обращений** к смежным сервисам и поддерживает комбинированные фильтры/сортировки (`OnlyInStock = true`, `Sort = Popular`, `MinPrice..MaxPrice`, `Category`).

---

## Структура слоя

```text
ProductsFlow.Catalog.ReadModel.Postgres/
├── Inject.cs                                              # AddCatalogReadModelPostgres: Singleton NpgsqlDataSource + EF Migrations DbContext
├── CatalogReadModelPostgresOptions.cs                     # ConnectionString, CommandTimeoutSeconds (IOptionsMonitor + ValidateOnStart)
├── Schema/
│   ├── CatalogProductCardRow.cs                           # EF-модель catalog_product_cards (4 watermarks) + processed_read_model_events
│   ├── CatalogReadModelDbContext.cs                       # EF Core для DDL-миграций и частичных B-Tree индексов PostgreSQL
│   ├── CatalogReadModelCursorCodec.cs                     # Zero-alloc курсор (SIMD SearchValues + stackalloc + Utf8JsonReader) для 4 сортировок
│   └── CatalogReadModelSql.cs                             # Атомарные INSERT ... ON CONFLICT ... WHERE watermark < EXCLUDED + tuple keyset SQL
├── PostgresCatalogProductCardReader.cs                    # ICatalogProductCardReader на Dapper поверх Singleton NpgsqlDataSource (0 ChangeTracker!)
└── PostgresCatalogProductCardProjector.cs                 # ICatalogProductCardProjector напрямую через NpgsqlDataSource (4 проектора)
```

---

## Жёсткие правила слоя

1. **Физическая изоляция БД (Polyglot CQRS):** Read-Model PostgreSQL — отдельная база данных, физически отделённая от write-БД MS SQL Server. Данные попадают сюда **исключительно через асинхронные события (Outbox → RabbitMQ → Worker → `ICatalogProductCardProjector`)**. Прямая синхронная запись из команд API (`Dual Write`) запрещена!
2. **`NpgsqlDataSource` строго `Singleton`:** создаётся один раз при старте хоста и освобождается DI-контейнером при завершении процесса. Запрещено создавать `NpgsqlDataSource` или `new NpgsqlConnection(connectionString)` в обход `NpgsqlDataSource` на каждый запрос.
3. **Запрет Read-Modify-Write в проекторе:** ни один метод `PostgresCatalogProductCardProjector` не имеет права делать `SELECT → проверить в C# → UPDATE`. Все проверки монотонности версий выполняются **атомарно внутри одного SQL-оператора** (`INSERT ... ON CONFLICT DO UPDATE ... WHERE watermark < EXCLUDED...`).
4. **Честная граница Eventual Consistency:** эта БД обслуживает только публичное чтение витрины, карточки, фильтрацию по наличию и рейтингу продаж. Критичные к точности финансовые операции (`GetCheckoutQuote` при оформлении заказа) читают напрямую строго согласованную write-БД и gRPC-контракты.

---

## Теоретическая основа слоя

### 1. Почему в микросервисах нельзя сделать SQL `VIEW`, а HTTP fan-out убивает SLA

В монолите единая таблица или `VIEW` легко объединяла 4 таблицы через `JOIN`:
```sql
SELECT p.*, u.role, u.is_active, i.available_stock, o.total_sold_count
FROM products p
JOIN users u ON u.id = p.user_id
JOIN inventory i ON i.product_id = p.id
LEFT JOIN product_sales o ON o.product_id = p.id
WHERE p.is_active = true AND u.is_active = true AND i.available_stock > 0
ORDER BY o.total_sold_count DESC;
```
В микросервисной архитектуре (**Database per Service**) у каждого сервиса своя изолированная БД. Попытка «склеить» карточку синхронными HTTP-вызовами из `Catalog API` (`Catalog → Identity + Inventory + Order`) приводит к 4 системным катастрофам:
1. **Деградация доступности (Availability Multiplication):** если доступность каждого из 4 сервисов 99.5%, то доступность синхронной цепочки падает до $0.995^4 \approx 98.0\%$ (более 14 часов простоя в месяц!). Падение сервиса аналитики продаж (`Order`) роняет открытие каталога.
2. **Усиление хвостовых задержек (Tail Latency Amplification):** p99 ответа страницы каталога становится равен $\max(p99_{\text{catalog}}, p99_{\text{identity}}, p99_{\text{inventory}}, p99_{\text{order}})$ + сетевые ретраи.
3. **Невозможность кросс-сервисной фильтрации и пагинации:** нельзя отфильтровать «только в наличии» (`Inventory`) и отсортировать «по популярности» (`Order`) с выдачей страницы 20 товаров без выкачивания тысяч записей в память API.
4. **Эффект N+1 по сети:** 20 карточек на странице превращаются в десятки межсервисных HTTP-запросов.

**Решение — выделенная кросс-сервисная Read-Model БД (CQRS Materialized View):**
- Чтение витрины изолировано от сбоев `Identity`, `Inventory` и `Order` — даже если все 3 соседних сервиса временно недоступны, каталог продолжает открываться за **< 3 мс**!
- Данные обновляются асинхронно по мере прихода событий из RabbitMQ (обычная задержка репликации — десятки миллисекунд).

### 2. Почему гибрид «EF Core Migrations (DDL) + Dapper & `NpgsqlDataSource` (Hot Path)» лучше крайностей

В .NET-проектах часто выбирают одну из двух крайностей: «только EF Core везде» или «только ручные SQL-скрипты и ручной парсинг `IDataReader` по индексам везде». Мы намеренно объединили сильные стороны трёх инструментов строго по их зоне ответственности:

- **Схема и индексы (DDL) — через `CatalogReadModelDbContext` (EF Core):**
  - Типобезопасное версионирование таблицы `catalog_product_cards`, таблицы идемпотентности `processed_read_model_events` и сложных **частичных индексов PostgreSQL** (`HasFilter(...)`).
  - Единый процесс миграций через `Host.Migrator` без самописных утилит прогона `.sql`-файлов.
- **Горячее чтение витрины (DQL) — через Dapper поверх `Singleton NpgsqlDataSource` ([`PostgresCatalogProductCardReader.cs`](PostgresCatalogProductCardReader.cs)):**
  - **0 аллокаций `DbContext`, `ChangeTracker`, LINQ Expression Trees** на каждый запрос каталога.
  - Чистый, читаемый и устойчивый к изменению порядка колонок маппинг строк через скомпилированный IL (`DynamicMethod`) вместо хрупкого ручного `reader.GetString(14)` по магическим индексам!
  - Полный контроль над специфичными конструкциями PostgreSQL: кортежный keyset `(total_sold_count, product_id) < (@sold, @id)`, частичные B-Tree индексы и явные `AS`-алиасы колонок.
- **Атомарные проекции записи (DML) — напрямую через `NpgsqlCommand` ([`PostgresCatalogProductCardProjector.cs`](PostgresCatalogProductCardProjector.cs)):**
  - Проектор не читает объекты, а выполняет чистый `ExecuteNonQueryAsync` (`INSERT ... ON CONFLICT DO UPDATE ... WHERE watermark < EXCLUDED`) с явными `NpgsqlDbType` — здесь микро-ORM не нужен.

### 3. Проблема out-of-order доставки между 4 микросервисами: 4 независимых Watermark + черновик `'pending'`

В распределённой системе с брокером сообщений RabbitMQ (at-least-once delivery, несколько очередей и воркеров) возникают **2 классические гонки**:

#### Гонка №1: Событие одного сервиса пришло позже более свежего (Stale Event)
Например, для товара `#A` событие `inventory.stock_updated (v=12)` обработалось раньше, чем задержавшееся `inventory.stock_updated (v=11)`.
- **Нельзя использовать один общий `version` на всю строку!** Версии `Catalog` (`SearchRevision = 3`), `Inventory` (`Version = 5042`) и `Order` (`Version = 89`) живут в разных независимых последовательностях.
- **Решение — 4 независимых Watermark-колонки** в `catalog_product_cards`:

| Микросервис | Колонки данных | Watermark-колонка | Атомарная защита в `CatalogReadModelSql` |
|---|---|---|---|
| **`Catalog`** | `name`, `description`, `price`, `category`, `status`, `created_at_utc`, `owner_id`, `image_s3_key` | `catalog_search_revision` | `WHERE catalog_product_cards.catalog_search_revision < EXCLUDED.catalog_search_revision` |
| **`Identity`** | `owner_role`, `owner_is_active` | `owner_projection_version` | `WHERE owner_id = @owner_id AND owner_projection_version < @outbox_version` |
| **`Inventory`** | `available_stock`, `reserved_stock` | `inventory_projection_version` | `WHERE catalog_product_cards.inventory_projection_version < EXCLUDED.inventory_projection_version` |
| **`Order`** | `total_sold_count` (`+= delta`), `last_sold_at_utc` | `order_projection_version` | `WHERE catalog_product_cards.order_projection_version < EXCLUDED.order_projection_version` |

Устаревшее событие из `Inventory` просто обновит `0 rows` и **никогда не затрёт** актуальный остаток и никак не помешает обновлениям от `Catalog` или `Order`.

#### Гонка №2: Событие `Inventory` или `Order` пришло РАНЬШЕ `product.created.v2` из `Catalog`!
Если бы проектор `Inventory` делал обычный `UPDATE catalog_product_cards SET available_stock = @stock WHERE product_id = @id`, то при отсутствии строки остаток был бы **навсегда потерян**!
- **Решение — паттерн Out-of-Order Skeleton Row (`status = 'pending'`):**
  - `ApplyInventoryStockSql` и `ApplyOrderCompletedSql` выполняют `INSERT ... ON CONFLICT (product_id) DO UPDATE`.
  - Если строки товара ещё нет, вставляется скрытая строка-черновик со статусом **`status = 'pending'`** и уже заполненными `available_stock` / `total_sold_count` и их watermark.
  - Все публичные запросы чтения (`GetByIdSql`, `BuildListSql`) строго фильтруют **`status = 'active' AND owner_is_active = true`**, поэтому недособранный черновик `'pending'` **невидим на витрине**.
  - Как только через 50 мс доходит `product.created.v2` от `Catalog`, `UpsertCatalogSnapshotSql` обновляет название, цену, категорию и переводит `status` из `'pending'` в `'active'`, **сохраняя уже записанные остатки и продажи**!

#### Идемпотентность инкрементальных счётчиков (`Order.TotalSoldCount += delta`)
В отличие от снимков (`available_stock = 15`), событие покупки несёт **дельту** (`quantityDelta = +2`). При повторной доставке сообщения RabbitMQ нельзя дважды прибавить `+2`!
- В `ApplyOrderCompletedSql` защита двойная:
  1. Условие `WHERE catalog_product_cards.order_projection_version < EXCLUDED.order_projection_version` не даёт повторно применить ту же или меньшую версию заказа.
  2. Таблица `processed_read_model_events` (`source_service, event_id`) позволяет вести журнал идемпотентности на уровне каждого входящего события.

### 4. Частичные покрывающие индексы PostgreSQL (Partial Indexes) и кортежный Keyset

В [`CatalogReadModelDbContext.cs`](Schema/CatalogReadModelDbContext.cs) созданы специализированные **частичные индексы PostgreSQL**:
- **`ix_catalog_cards_public_newest`:** `(created_at_utc DESC, product_id DESC) WHERE status = 'active' AND owner_is_active = true`
- **`ix_catalog_cards_public_price`:** `(price ASC, product_id ASC) WHERE status = 'active' AND owner_is_active = true`
- **`ix_catalog_cards_public_popular`:** `(total_sold_count DESC, product_id DESC) WHERE status = 'active' AND owner_is_active = true`
- **`ix_catalog_cards_public_in_stock`:** `(category, price, product_id) WHERE status = 'active' AND owner_is_active = true AND available_stock > 0`

Почему это драматически быстрее обычных индексов:
1. Удалённые (`deleted`), неактивные (`inactive`), черновики (`pending`) и товары заблокированных продавцов (`owner_is_active = false`) **вообще не попадают в B-Tree витрины** — индекс компактнее и полностью помещается в `shared_buffers` PostgreSQL.
2. Запрос `ListProductCards` с фильтром `OnlyInStock = true` и сортировкой `Popular` с курсором:
   ```sql
   WHERE status = 'active' AND owner_is_active = true AND available_stock > 0
     AND (total_sold_count, product_id) < (@cursor_sold_count, @cursor_id)
   ORDER BY total_sold_count DESC, product_id DESC
   LIMIT @limit_plus_1;
   ```
   Выполняет чистый **Index Scan** за $O(\log N)$ без `OFFSET`, без `Sort` в памяти и с нативным кортежным сравнением PostgreSQL `(a, b) < (@a, @b)`.

---

## Карта паттернов слоя

| Паттерн | Где реализован в коде | Зачем нужен |
|---|---|---|
| **Polyglot CQRS Materialized View** | Весь проект (`PostgresCatalogProductCardReader` / `Projector`) | Заменяет монолитный SQL `VIEW` отдельной Read-Model БД PostgreSQL с 0 HTTP-вызовов при чтении витрины. |
| **Per-Source Watermark** | `CatalogProductCardRow` + `CatalogReadModelSql` | 4 независимых маркера версий позволяют безопасно обрабатывать out-of-order события от 4 сервисов. |
| **Skeleton / Pending Row (Out-of-Order Tolerance)** | `CatalogReadModelSql.ApplyInventoryStockSql`, `ApplyOrderCompletedSql` | Сохраняет данные `Inventory`/`Order`, пришедшие раньше создания товара в `Catalog`, не показывая недособранную карточку на витрине. |
| **Atomic Upsert (`ON CONFLICT ... WHERE`)** | [`Schema/CatalogReadModelSql.cs`](Schema/CatalogReadModelSql.cs) | Исключает гонки Read-Modify-Write при параллельной обработке событий несколькими воркерами. |
| **Hybrid DDL + Dapper + Raw SQL** | `CatalogReadModelDbContext` (DDL) + Dapper (`Reader`) + `NpgsqlDataSource` (`Projector`) | Сочетает EF Core миграции, чистый IL-маппинг Dapper на чтении и нулевой оверхед на write-проекциях. |
| **Tuple Keyset Pagination (4 sorts)** | `CatalogReadModelSql.BuildListSql` + `CatalogReadModelCursorCodec` | Стабильная пагинация по `Newest`, `PriceAsc`, `PriceDesc`, `Popular` за $O(\log N)$. |
| **Zero-Alloc Binary/UTF-8 Cursor Codec** | [`Schema/CatalogReadModelCursorCodec.cs`](Schema/CatalogReadModelCursorCodec.cs) | Декодирует Base64Url-курсор на стеке с SIMD-проверкой алфавита. |

---

## Конструкции C# и внутреннее устройство .NET в этом слое

### 1. `Singleton NpgsqlDataSource` (Npgsql 7+ / 10)
В [`Inject.cs`](Inject.cs) регистрируется единый `NpgsqlDataSource` через `NpgsqlDataSourceBuilder`:
- **Единый встроенный пул физических TCP-соединений** с автоматической очисткой idle-соединений и асинхронным мультиплексированием/пипелайнингом.
- **Автоматическое кэширование Prepared Statements (Auto-Prepare):** при повторяющемся выполнении параметризованных запросов `CatalogReadModelSql` Npgsql автоматически переводит их в серверные бинарные prepared statements PostgreSQL — БД пропускает этапы парсинга SQL и построения дерева разбора на каждом запросе.
- В [`PostgresCatalogProductCardReader`](PostgresCatalogProductCardReader.cs) и [`PostgresCatalogProductCardProjector`](PostgresCatalogProductCardProjector.cs) используется `await using var command = dataSource.CreateCommand(sql)`: Npgsql сам берёт соединение из пула при `ExecuteReaderAsync()`/`ExecuteNonQueryAsync()` и **автоматически возвращает его в пул** при `DisposeAsync()` команды (даже без ручного `OpenConnectionAsync()`).

### 2. Внутреннее устройство Dapper (`DynamicMethod` IL-эмиссия), `CommandDefinition` и 3 главные ловушки с PostgreSQL
В [`PostgresCatalogProductCardReader.cs`](PostgresCatalogProductCardReader.cs) применён **Dapper** поверх `await using var connection = await dataSource.OpenConnectionAsync(cancellationToken)`:
- **Как Dapper достигает скорости почти сырого `IDataReader`:** при первом выполнении пары `(SQL-шаблон, CatalogProductCardReadRow)` Dapper генерирует в памяти низкоуровневый **IL-метод (`System.Reflection.Emit.DynamicMethod`)**, который напрямую читает поля `IDataReader` по индексам и заполняет свойства DTO, и кэширует скомпилированный делегат в внутреннем `ConcurrentDictionary`. На всех последующих запросах **0 runtime-рефлексии** и 0 `ChangeTracker`.
- **Ловушка №1 — потеря `CancellationToken` в Dapper:** обычные перегрузки `connection.QueryAsync<T>(sql, param)` **не принимают `CancellationToken`** — если клиент закрыл браузер, SQL-запрос продолжает нагружать PostgreSQL! Поэтому у нас **всегда** используется **`new CommandDefinition(sql, parameters, commandTimeout: timeoutSeconds, cancellationToken: cancellationToken)`**.
- **Ловушка №2 — `Npgsql` `timestamptz` → `DateTime (Utc)` vs `DateTimeOffset`:** драйвер Npgsql при чтении колонки `timestamptz` через `IDataReader.GetValue(i)` (который вызывает Dapper) возвращает `DateTime` с `DateTimeKind.Utc`, а не `DateTimeOffset`, что без защиты падает с `InvalidCastException`. Чтобы **не загрязнять глобальное статическое состояние** процесса через `SqlMapper.AddTypeHandler<DateTimeOffset>` и строго валидировать `status` (`"active" | "inactive" | "deleted"`), Dapper материализует строки во внутренний плоский **`CatalogProductCardReadRow`**, а `ToRecord()` детерминированно собирает `CatalogProductCardRecord`.
- **Ловушка №3 — глобальный `DefaultTypeMap.MatchNamesWithUnderscores = true`:** мутация глобального статического флага способна неожиданно повлиять на другие модули и тесты. Вместо него в [`CatalogReadModelSql.cs`](Schema/CatalogReadModelSql.cs) заданы **явные SQL-алиасы** (`product_id AS ProductId`, `total_sold_count AS TotalSoldCount`), делающие контракт между `snake_case` БД и `PascalCase` C# прозрачным.
- **Явный `DbType` в `DynamicParameters`:** параметры `ListAsync` передаются с явным `DbType` (`DbType.Decimal`, `DbType.Guid`, `DbType.DateTime` с `UtcDateTime`, `DbType.Int64`) для стабильных планов PostgreSQL.

### 3. SIMD `SearchValues<char>`, `stackalloc`, `Utf8JsonReader` и UTF-8 литералы (`"..."u8`) в `CatalogReadModelCursorCodec`
В [`Schema/CatalogReadModelCursorCodec.cs`](Schema/CatalogReadModelCursorCodec.cs):
- `SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_")` использует аппаратные инструкции **AVX2/SSE4.1**, проверяя валидность алфавита Base64Url курсора за доли наносекунды на символ.
- Для небольших курсоров буферы декодирования (`stackalloc char[256]`, `stackalloc byte[256]`) выделяются **на стеке потока** — 0 аллокаций в куче Gen 0!
- `Utf8JsonReader` (`ref struct`) разбирает JSON напрямую из `ReadOnlySpan<byte>`, сравнивая имена полей через UTF-8 литералы (`"s"u8`, `"v"u8`, `"id"u8`) без создания `JsonDocument` и без промежуточных `string`.

---

## Антипаттерны, которые мы рассмотрели и осознанно НЕ взяли

| Антипаттерн | В чём скрытая опасность | Что используем вместо него |
|---|---|---|
| **Синхронный HTTP fan-out (`Catalog → Identity + Inventory + Order`) при чтении каталога** | Падение `Order` или `Inventory` роняет витрину; хвостовая задержка растёт кратно; невозможны фильтры `OnlyInStock` + `Popular` с пагинацией. | Асинхронная материализация в выделенную PostgreSQL Read-Model БД (`0` HTTP на чтении). |
| **Dual Write: писать из `CreateProductCommandHandler` сразу в MS SQL и в PostgreSQL Read-Model** | Без распределённых транзакций (2PC) сбой сети после коммита первой БД оставляет вечный рассинхрон данных. | Единственная запись в MS SQL (Event Store + Outbox) → асинхронный проектор из RabbitMQ. |
| **Read-Modify-Write (`SELECT` → `if (v > old)` → `UPDATE`) в проекторе** | При параллельной доставке двух сообщений возникает гонка TOCTOU, и старое событие перезаписывает свежее состояние. | Атомарный `INSERT ... ON CONFLICT DO UPDATE ... WHERE watermark < EXCLUDED`. |
| **Обычный `UPDATE` для `Inventory`/`Order` без `INSERT ... ON CONFLICT`** | Если событие остатков пришло на 20 мс раньше `product.created.v2`, остатки тихо теряются навсегда. | Автоматическое создание скрытого черновика `status = 'pending'`, невидимого на витрине до прихода снимка `Catalog`. |
| **Один глобальный `version` вместо 4 watermarks** | Разные микросервисы имеют независимые счётчики версий — сравнение версии `Order` с `SearchRevision` `Catalog` сломало бы проекцию. | 4 независимые watermark-колонки (`catalog_search_revision`, `owner_projection_version`, `inventory_projection_version`, `order_projection_version`). |
| **Использование EF Core `DbContext` + `ChangeTracker` на горячем чтении витрины** | Избыточные аллокации `DbContext`, Expression Trees и `ChangeTracker` там, где нет агрегатов и сложной бизнес-логики. | Гибрид: EF Core только для DDL-миграций + **Dapper** поверх `Singleton NpgsqlDataSource` на чтении витрины. |
| **Вызов Dapper `QueryAsync(sql, param)` без `CommandDefinition`** | Полностью игнорирует `CancellationToken` и `CommandTimeout`: отменённые HTTP-запросы продолжают нагружать PostgreSQL. | Всегда оборачиваем вызов в `new CommandDefinition(..., commandTimeout, cancellationToken: cancellationToken)`. |
| **Глобальная мутация `DefaultTypeMap.MatchNamesWithUnderscores = true` и `SqlMapper.AddTypeHandler`** | Скрытое статическое состояние на весь процесс может сломать маппинг других сервисов или тестов. | Явные SQL `AS`-алиасы в `CatalogReadModelSql` + локальный `CatalogProductCardReadRow` с детерминированным `ToRecord()`. |
| **Создание `NpgsqlDataSource` на каждый запрос (`Scoped` / `Transient`)** | Убивает пул соединений и кэш prepared statements, приводя к исчерпанию `max_connections` PostgreSQL. | Строго `Singleton NpgsqlDataSource` с автоматическим `Dispose` при остановке хоста. |
