# ProductsFlow.Catalog.Persistence.SqlServer — Памятка слоя

Целевой write-адаптер **MS SQL Server** для микросервиса `Catalog`. Реализует порты хранения ядра (`ICatalogUnitOfWorkFactory`, `IProductRepository`, `IProductImageReader`, `IProductListQuery`, `IOwnerReadModel`, `IProductAuditReader`, `IProcessedIdentityEventRepository`, `IOwnerSearchStateStore`, `IOutboxTransactionFactory`) поверх общей библиотеки [`ProductsFlow.Persistence.SqlServer`](../../../../../libs/ProductsFlow.Persistence.SqlServer/README.md).

Хранит источник истины (`dbo.event_store_streams` / `dbo.event_store_events`), Transactional Outbox (`dbo.outbox_messages`), Transactional Inbox (`dbo.processed_messages`), синхронную проекцию витрины (`dbo.products` с точным `DECIMAL(18, 2)`), метаданные изображений (`dbo.product_images`), аудит (`dbo.product_audit_logs`), проекцию владельцев (`dbo.owner_read_model`) и состояние владельцев для воркера поиска (`dbo.owner_search_state`).

---

## Структура слоя

```text
ProductsFlow.Catalog.Persistence.SqlServer/
├── Inject.cs                                              # AddCatalogSqlServerPersistence: AddPooledDbContextFactory + IOptionsMonitor + ValidateOnStart
├── CatalogSqlServerOptions.cs                             # ConnectionString, CommandTimeoutSeconds (валидация DataAnnotations на старте)
├── Persistence/
│   ├── CatalogSqlServerDbContext.cs                       # Stateless DbContext (0 per-request полей — полностью совместим с DbContextPool!)
│   ├── Models/
│   │   ├── SqlServerProductRow.cs                         # Синхронная проекция dbo.products (decimal Price — точные деньги!)
│   │   ├── SqlServerProductImageRow.cs                    # Метаданные S3-изображения (S3Key, ContentType, SizeBytes, UpdatedAt)
│   │   ├── SqlServerProductAuditRow.cs                    # Неизменяемый журнал аудита dbo.product_audit_logs
│   │   ├── SqlServerOwnerRow.cs                           # Проекция владельца с раздельными версиями RoleVersion / ActivityVersion
│   │   ├── SqlServerProcessedIdentityEventRow.cs          # Transactional Inbox для событий Identity (PK_processed_messages)
│   │   └── SqlServerOwnerSearchStateRow.cs                # Локальное состояние владельца для SearchWorker (IsActive + ProjectionVersion)
│   └── Configurations/
│       └── SqlServerProductRowConfiguration.cs            # decimal(18,2), фильтрованные keyset-индексы WHERE [is_active] = 1, FK/PK
├── EventSourcing/
│   ├── SqlServerProductEventJsonContext.cs                # [JsonSerializable] Source Generator (0 рефлексии, строгий RespectRequiredConstructorParameters)
│   ├── SqlServerProductEventCodec.cs                      # Версионированное кодирование и replay агрегата Product (включая tombstone Delete)
│   └── SqlServerProductProjection.cs                      # Маппинг SqlServerProductRow <-> доменного ProductState
├── Transactions/
│   ├── SqlServerCatalogOperationContext.cs                # ActorUserId и TraceContext вынесены из DbContext ради пулинга DbContextPool
│   ├── SqlServerCatalogUnitOfWork.cs                      # Граница ACID-транзакции с защитой от двойного отката и возвратом контекста в пул
│   └── SqlServerCatalogUnitOfWorkFactory.cs               # Прямая сборка UoW из IDbContextFactory без IServiceScope и без рефлексии
└── Repositories/
    ├── SqlServerProductRepository.cs                      # WITH (UPDLOCK, ROWLOCK) + EF.CompileAsyncQuery + Event Store + Outbox + Audit
    ├── SqlServerProductImageReader.cs                     # Узкий ISP-читатель IProductImageReader поверх пулируемого IDbContextFactory (0 write-tx)
    ├── SqlServerProductListQuery.cs                       # Двунаправленный keyset без Postgres ValueTuple: (Price > @p) OR (Price = @p AND Id > @id)
    ├── SqlServerOwnerReadModel.cs                         # Атомарный ExecuteUpdateAsync с независимыми версиями полей + EF.CompileAsyncQuery
    ├── SqlServerProductAuditReader.cs                     # EF.CompileAsyncQuery (IAsyncEnumerable) для горячего чтения аудита
    ├── SqlServerProcessedIdentityEventRepository.cs       # Идемпотентный Transactional Inbox через SqlServerInsert.TryAddAsync
    └── SqlServerOwnerSearchStateStore.cs                  # Upsert + Savepoint для SearchWorker поверх пулируемого IDbContextFactory
```

---

## Жёсткие правила слоя

1. **Полная чистота `DbContext` для пулинга (`AddPooledDbContextFactory`):** в [`CatalogSqlServerDbContext`](Persistence/CatalogSqlServerDbContext.cs) категорически запрещены любые изменяемые per-request поля (`ActorUserId`, `TraceContext`, `TenantId`) и переопределение `OnConfiguring` для изменения опций. Вся контекстная метаинформация операции живёт в отдельном [`SqlServerCatalogOperationContext`](Transactions/SqlServerCatalogOperationContext.cs).
2. **Единый строгий порядок блокировок (Deadlock Prevention):** любая мутация агрегата (`GetByIdAsync(forUpdate: true)`, `SaveAsync`, `UpsertProductImageAsync`, `DeleteProductImageAsync`) всегда захватывает блокировки в строго одинаковом порядке:
   - сначала **`dbo.products WITH (UPDLOCK, ROWLOCK)`**,
   - затем **`dbo.event_streams WITH (UPDLOCK, ROWLOCK)`**.
   Благодаря единому каноническому порядку граф ожидания не может образовать цикл (AB/BA deadlock невозможен).
3. **Точная десятичная арифметика `DECIMAL(18, 2)`:** никаких `FLOAT`/`REAL`/`double` в схеме, запросах и курсорах.
4. **Запрет миграций из `Host.Api`:** схема БД применяется только через `Host.Migrator` (отдельный Kubernetes Job перед выкаткой подов API).
5. **Узкие ISP-читатели вне write-транзакции:** `SqlServerProductImageReader` и `SqlServerOwnerSearchStateStore` берут пулируемый `DbContext` напрямую из `IDbContextFactory<CatalogSqlServerDbContext>` и работают в `AsNoTracking()` — сценарию поиска (`SearchProductsQueryHandler`) не нужно открывать физическую write-транзакцию SQL Server.

---

## Теоретическая основа слоя

### 1. Внутреннее устройство EF Core `ChangeTracker` и почему `AddPooledDbContextFactory` критичен под нагрузкой

Когда приложение вызывает `new CatalogSqlServerDbContext(...)` на каждый запрос (обычный `AddDbContext`), происходит гораздо больше работы, чем просто аллокация одного объекта:
1. Создаётся сам `DbContext` и внутренний граф сервисов scoped-уровня (`StateManager`, `ChangeDetector`, `EntityGraphAttacher`, `InternalEntityEntryFactory`, словари `IdentityMap` для каждого отслеживаемого типа).
2. При загрузке сущностей **без `AsNoTracking()`** `StateManager` для каждой строки создаёт **Snapshot-массив оригинальных значений всех свойств** (чтобы позже `DetectChanges()` мог понять, какие колонки попадут в `UPDATE`).
3. Когда HTTP-запрос задерживается на 50–100 мс, этот граф переживает сборку **Gen 0** и продвигается в **Gen 1 / Gen 2**, увеличивая паузы GC.

**Как работает `AddPooledDbContextFactory<CatalogSqlServerDbContext>`:**
- EF Core поддерживает потокобезопасный пул уже инициализированных экземпляров `CatalogSqlServerDbContext` (по умолчанию до 1024 инстансов — `defaultPoolSize`).
- При `await contextFactory.CreateDbContextAsync()` контекст выдаётся из пула за **наносекунды с 0 аллокациями внутреннего графа сервисов**.
- При `await context.DisposeAsync()` в конце [`SqlServerCatalogUnitOfWork`](Transactions/SqlServerCatalogUnitOfWork.cs) контекст **не уничтожается**: EF Core вызывает внутренний `ResetState()` (очищает `ChangeTracker` и возвращает состояние к заводскому) и возвращает объект в пул.
- В [`SqlServerCatalogUnitOfWorkFactory`](Transactions/SqlServerCatalogUnitOfWorkFactory.cs) мы также отказались от `IServiceScopeFactory` + `ActivatorUtilities.CreateInstance` (который использует runtime-рефлексию при каждом `BeginAsync`): все репозитории создаются прямым `new`, поэтому начало транзакции не тратит ни единого цикла на DI-резолвинг или рефлексию.

### 2. Как работает `EF.CompileAsyncQuery` и что он экономит

При каждом вызове обычного LINQ-запроса EF Core (`await context.Images.AsNoTracking().SingleOrDefaultAsync(x => x.ProductId == id)`):
1. C#-компилятор на каждый вызов **аллоцирует в куче новое дерево выражений (`Expression<Func<...>>`)** + класс замыкания (display class) для захваченной переменной `id`.
2. EF Core обходит это дерево выражений визитором, вычисляет структурный хэш дерева и ищет скомпилированный делегат в `IMemoryCache` (`CompiledQueryCache`).
3. Только после cache-lookup выполняется параметризованный SQL-запрос.

**Предкомпилированный запрос (`EF.CompileAsyncQuery`):**
```csharp
private static readonly Func<CatalogSqlServerDbContext, Guid, CancellationToken, Task<SqlServerProductImageRow?>>
    GetByIdCompiled = EF.CompileAsyncQuery(
        (CatalogSqlServerDbContext db, Guid productId, CancellationToken _) =>
            db.Images.AsNoTracking().SingleOrDefault(row => row.ProductId == productId));
```
- Дерево выражений строится и компилируется в финальный делегат ADO.NET **ровно один раз** при первом обращении к `static readonly`-полю.
- Каждый последующий вызов — это **прямой вызов статического делегата**: 0 аллокаций `Expression` nodes, 0 аллокаций display class, 0 обходов дерева и 0 обращений к `CompiledQueryCache`.
- Применено во всех горячих точечных запросах: `SqlServerProductRepository.GetProductImageAsync`, `SqlServerProductRepository.ReadHistoryAsync` (`ProductExistsCompiled`), `SqlServerProductImageReader.GetProductImageAsync`, `SqlServerOwnerReadModel.GetAsync`, `SqlServerProductAuditReader.GetByProductAsync`, `SqlServerProcessedIdentityEventRepository.GetAsync`.

### 3. Двунаправленный Keyset Pagination в T-SQL без `ValueTuple` + нюанс сортировки `UNIQUEIDENTIFIER`

В PostgreSQL ключевая пагинация записывается кортежем `(price, id) > (@price, @id)` через `EF.Functions.GreaterThan(ValueTuple.Create(...), ...)`. **В T-SQL (MS SQL Server) сравнение кортежей (row-value comparisons) не поддерживается синтаксисом!**

Поэтому в [`SqlServerProductListQuery.cs`](Repositories/SqlServerProductListQuery.cs) используется алгебраически эквивалентный лексикографический предикат:
```sql
WHERE ([p].[price] > @p_price)
   OR ([p].[price] = @p_price AND [p].[id] > @p_id)
ORDER BY [p].[price] ASC, [p].[id] ASC
OFFSET 0 ROWS FETCH NEXT @p_limit_plus_1 ROWS ONLY -- или SELECT TOP (@p)
```
Под этот запрос в [`SqlServerProductRowConfiguration.cs`](Persistence/Configurations/SqlServerProductRowConfiguration.cs) созданы **фильтрованные составные индексы**:
- `IX_products_active_created_id` по `(created_at DESC, id DESC) WHERE [is_active] = 1`
- `IX_products_active_price_id` по `(price ASC, id ASC) WHERE [is_active] = 1`
- `IX_products_active_category_price_id` по `(category, price, id) WHERE [is_active] = 1`

> **Важный нюанс MS SQL Server (`UNIQUEIDENTIFIER` vs .NET `Guid`):**
> MS SQL Server сортирует `UNIQUEIDENTIFIER` **не лексикографически по строке**, а по специальному порядку байтов (начиная с последних 6 байт `Node`, затем `ClockSeq`, и только потом `Data1..3`)! Именно поэтому в `SqlServerProductListQuery` используется `row.Id.CompareTo(cursorId) > 0`, транслируемый EF Core в нативный оператор SQL Server `[p].[id] > @cursorId` (сравнение идёт по внутреннему порядку SQL Server, совпадающему с `ORDER BY [p].[id]`). А при создании новых сущностей генерация `Guid.CreateVersion7()` (.NET 9+) дополнительно улучшает локальность вставки в B-Tree.

### 4. Event Sourcing + Синхронная проекция + Outbox + Audit в одной ACID-транзакции

При выполнении команды `SaveAsync(product)` в [`SqlServerProductRepository.cs`](Repositories/SqlServerProductRepository.cs) внутри единой транзакции MS SQL Server происходят 5 атомарных действий:
1. Блокировка строки `dbo.products WITH (UPDLOCK, ROWLOCK)`.
2. Дозапись доменных событий в `dbo.event_store_events` с проверкой `expectedVersion` (`SqlServerEventStore.AppendAsync`) — при конкурентном изменении возвращается `ConcurrencyConflict` без порчи данных.
3. Обновление/удаление строки в синхронной проекции `dbo.products` (нужна для `GetCheckoutQuote`, `ListProducts` и строгих проверок существования).
4. Добавление человекочитаемого diff в `dbo.product_audit_logs`.
5. Запись интеграционных событий (`PublishesToOutbox == true`) в `dbo.outbox_messages` (`SqlServerTransactionalEventOutbox`).

Если любой из шагов упадёт (или откатится Savepoint), **все 5 таблиц останутся в идеально согласованном состоянии** — невозможно получить событие в RabbitMQ без записи в Event Store или обновлённую цену без записи в аудите.

### 5. Атомарное применение частичных событий владельца (`ExecuteUpdateAsync` с независимыми версиями)

События от `Identity` могут приходить не по порядку и затрагивать только одно поле (например, `user.role_changed` меняет только `role`, а `user.deactivated` — только `is_active`). В [`SqlServerOwnerReadModel.cs`](Repositories/SqlServerOwnerReadModel.cs):
- Хранятся две независимые колонки-маркеры: `role_version` и `activity_version` (плюс общий `last_applied_outbox_id`).
- Вставка нового владельца выполняется идемпотентно через `SqlServerInsert.TryAddAsync` (защита от `2627` при параллельной доставке).
- Обновление существующего владельца выполняется **одним условным `UPDATE` через EF Core `ExecuteUpdateAsync`** (0 предварительных `SELECT` и 0 загрузок в `ChangeTracker`!), обновляя только те поля, чья версия строго меньше `outboxId`.

---

## Карта паттернов слоя

| Паттерн | Где реализован в коде | Зачем нужен |
|---|---|---|
| **Unit of Work (Pooled)** | [`Transactions/SqlServerCatalogUnitOfWork.cs`](Transactions/SqlServerCatalogUnitOfWork.cs), [`SqlServerCatalogUnitOfWorkFactory.cs`](Transactions/SqlServerCatalogUnitOfWorkFactory.cs) | Управляет границей ACID-транзакции и возвращает пулируемый `CatalogSqlServerDbContext` в пул при `DisposeAsync()`. |
| **Repository + Event Sourcing** | [`Repositories/SqlServerProductRepository.cs`](Repositories/SqlServerProductRepository.cs) | Инкапсулирует загрузку агрегата через replay потока событий и атомарную запись Event Store + проекции + аудита + Outbox. |
| **Interface Segregation (Narrow Reader)** | [`Repositories/SqlServerProductImageReader.cs`](Repositories/SqlServerProductImageReader.cs) | Предоставляет `IProductImageReader` для сценариев поиска поверх пулируемого `IDbContextFactory` без открытия write-транзакции. |
| **Versioned Event Codec (Anti-Corruption)** | [`EventSourcing/SqlServerProductEventCodec.cs`](EventSourcing/SqlServerProductEventCodec.cs) | Отделяет схему JSON в Event Store (`SchemaVersion = 1`) от CLR-имён типов, защищая историю от рефакторинга классов. |
| **Canonical Lock Ordering** | [`Repositories/SqlServerProductRepository.cs`](Repositories/SqlServerProductRepository.cs) | Всегда блокирует `dbo.products` перед `dbo.event_streams`, исключая перекрёстные взаимоблокировки (deadlock `1205`). |
| **Set-Based Conditional Update** | [`Repositories/SqlServerOwnerReadModel.cs`](Repositories/SqlServerOwnerReadModel.cs) | Обновляет проекцию владельца одним атомарным `ExecuteUpdateAsync` без `SELECT → modify → UPDATE` гонок. |
| **Transactional Inbox** | [`Repositories/SqlServerProcessedIdentityEventRepository.cs`](Repositories/SqlServerProcessedIdentityEventRepository.cs) | Дедуплицирует входящие сообщения RabbitMQ в одной транзакции с применением проекции владельца. |
| **Keyset Pagination (T-SQL)** | [`Repositories/SqlServerProductListQuery.cs`](Repositories/SqlServerProductListQuery.cs) | Обеспечивает стабильную пагинацию за $O(\log N)$ на любой глубине без `OFFSET` и без Postgres `ValueTuple`. |

---

## Конструкции C# и внутреннее устройство .NET в этом слое

### 1. `System.Text.Json` Source Generation (`SqlServerProductEventJsonContext`)
В [`SqlServerProductEventJsonContext.cs`](EventSourcing/SqlServerProductEventJsonContext.cs) настроен генератор времени компиляции:
```csharp
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    RespectRequiredConstructorParameters = true,
    RespectNullableAnnotations = true)]
[JsonSerializable(typeof(SqlServerProductEventData))]
internal sealed partial class SqlServerProductEventJsonContext : JsonSerializerContext;
```
- **0 runtime-рефлексии и 0 `Reflection.Emit`:** C#-код сериализации и десериализации генерируется компилятором Roslyn в момент сборки.
- **Строгая защита целостности Event Store (`RespectRequiredConstructorParameters = true`):** если в сохранённом JSON-снимке отсутствует обязательное поле (`price`, `createdAt`, `isActive`), десериализатор **немедленно выбрасывает `JsonException`** вместо тихой подстановки `default` (`0m`, `false`, `0001-01-01`) — повреждённое событие никогда не превратится в тихо испорченный товар.
- **Полная готовность к Native AOT / Trimming.**

### 2. Перегрузка `EF.CompileAsyncQuery` для `IAsyncEnumerable<T>` vs `Task<T>`
В [`SqlServerProductAuditReader.cs`](Repositories/SqlServerProductAuditReader.cs) коллекция записей аудита читается через потоковый скомпилированный запрос:
```csharp
private static readonly Func<CatalogSqlServerDbContext, Guid, IAsyncEnumerable<SqlServerProductAuditRow>>
    GetByProductCompiled = EF.CompileAsyncQuery(
        (CatalogSqlServerDbContext db, Guid productId) =>
            (IQueryable<SqlServerProductAuditRow>)db.Audit.AsNoTracking()
                .Where(row => row.ProductId == productId)
                .OrderByDescending(row => row.CreatedAt)
                .ThenByDescending(row => row.Id));
```
- Обратите внимание на явное приведение `(IQueryable<SqlServerProductAuditRow>)`: оно устраняет неоднозначность перегрузок `EF.CompileAsyncQuery` (`IOrderedQueryable<T>` vs `IQueryable<T>`), гарантируя выбор потоковой перегрузки `IAsyncEnumerable<T>`.
- Маппинг происходит напрямую в `await foreach` в итоговый `List<ProductAuditEntry>` — **без промежуточного `List<SqlServerProductAuditRow>` и без LINQ `.Select().ToArray()`**.

### 3. EF Core 10 Read-Optimized Runtime Model vs `IDesignTimeModel`
В EF Core 10 для ускорения старта и уменьшения потребления RAM рантаймовая модель `context.Model` оптимизирована и **не хранит design-time метаданные** вроде текстов `CHECK`-ограничений (`GetCheckConstraints()`). Для инспекции ограничений (`ISJSON`) в тестах и инструментах миграции используется `context.GetService<IDesignTimeModel>().Model`.

### 4. Отсутствие лишних LINQ-аллокаций на горячих путях
В `SqlServerProductRepository.PersistAsync` (фильтрация событий для Outbox) и `GetProductImagesByIdsAsync` (конвертация `ProductId` → `Guid[]`) используются прямые `for`-циклы по `IReadOnlyList<T>` с ленивой аллокацией буфера — 0 делегатов, 0 итераторов `WhereListIterator<T>` и 0 лишних промежуточных массивов.

---

## Антипаттерны, которые мы рассмотрели и осознанно НЕ взяли

| Антипаттерн | В чём скрытая опасность | Что используем вместо него |
|---|---|---|
| **Хранение `ActorUserId` / `TraceContext` внутри `DbContext` при `AddPooledDbContextFactory`** | После возврата контекста в пул следующий HTTP-запрос чужого пользователя увидит старый `ActorUserId` — критическая уязвимость безопасности! | Stateless [`CatalogSqlServerDbContext`](Persistence/CatalogSqlServerDbContext.cs) + отдельный per-UoW [`SqlServerCatalogOperationContext`](Transactions/SqlServerCatalogOperationContext.cs). |
| **Использование `ActivatorUtilities.CreateInstance` внутри `UnitOfWorkFactory.BeginAsync`** | Runtime-рефлексия и поиск конструктора на каждую транзакцию БД + ненужная аллокация `IServiceScope`. | Прямое конструирование через `new` в [`SqlServerCatalogUnitOfWorkFactory`](Transactions/SqlServerCatalogUnitOfWorkFactory.cs) поверх пулируемого `IDbContextFactory`. |
| **Перенос Postgres `EF.Functions.GreaterThan(ValueTuple.Create(...))` или `.ForUpdate()` в SQL Server** | Провайдер `Microsoft.EntityFrameworkCore.SqlServer` не умеет транслировать эти расширения — мгновенный `InvalidOperationException` в рантайме. | Лексикографический T-SQL предикат в [`SqlServerProductListQuery`](Repositories/SqlServerProductListQuery.cs) и хинт `WITH (UPDLOCK, ROWLOCK)`. |
| **Хранение цены товара в `FLOAT` / `double`** | Бинарная погрешность округления IEEE 754 (`0.1 + 0.2 != 0.3`) ломает финансовые расчёты и фильтры цены. | Точный тип `DECIMAL(18, 2)` в SQL Server и `decimal` во всём C#-коде. |
| **Хранение CLR-имени типа (`$type: "MyApp.Events.ProductCreated, MyApp"`) в Event Store** | Переименование класса или пространства имён ломает чтение всей исторической базы Event Store. | Изолированный версионированный конверт `SchemaVersion = 1` + стабильные имена `ProductEventType` (`product.created.v2`) в [`SqlServerProductEventCodec`](EventSourcing/SqlServerProductEventCodec.cs). |
| **Применение миграций (`Database.MigrateAsync()`) при старте `Host.Api`** | При одновременном запуске 5 реплик в Kubernetes возникает гонка DDL-блокировок и частичное падение подов. | Выделенный `Host.Migrator` (Kubernetes Job / init-контейнер) до выкатки трафика. |
| **Загрузка сущностей `ExecuteUpdateAsync` через `SELECT` + `SaveChangesAsync` в `OwnerReadModel`** | Двойной round-trip к БД + риск потерянного обновления (lost update) при параллельных событиях роли и активности. | Один атомарный условный `ExecuteUpdateAsync` с независимыми `RoleVersion` и `ActivityVersion`. |
