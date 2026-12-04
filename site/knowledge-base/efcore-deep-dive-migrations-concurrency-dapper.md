# EF Core 10 глубоко: DbContext, Infrastructure-слой, миграции, конкурентность и Dapper

Практический конспект уровня **Middle → Senior** по доступу к реляционным БД в .NET 10 на реальном примере платформы **CommerceFlow (ProductsFlow)**: жизненный цикл `DbContext` (пулируемая фабрика DbContext — Pooled переиспользует инстансы контекста на highload, экономя аллокации Gen0) и `AddPooledDbContextFactory`, физическая изоляция контекстов (Bulkhead `order-db` vs `order-saga-db`), тюнинг логирования под 20 000 RPS, `IEntityTypeConfiguration<T>`, 3-фазный Checkout, `Leased Outbox` с частичной фиксацией префикса, `fillfactor = 80` (HOT-обновления), PreSync-миграторы и запрет `EF InMemory`.

## 1. Чёткое разделение ответственности: EF Core 10 для записи vs Dapper для чтения

- **EF Core 10 — только для Write-моделей:** контекст задействован исключительно для сохранения агрегатов, соблюдения транзакционных инвариантов, управления схемой/миграциями и обслуживания Transactional Outbox/Inbox.
- **Отказ от Change Tracker на горячем чтении:** высоконагруженные запросы витрины, поиска, курсоров и проекций выполняются в обход Change Tracker — через Dapper / прямой `NpgsqlCommand` и денормализованные витрины в PostgreSQL, OpenSearch и MongoDB.
- **`DbContext` НЕ потокобезопасен:** нельзя разделять один экземпляр между `Task.WhenAll(...)` или регистрировать его как `Singleton` (Captive Dependency). В ASP.NET Core стандарт — `Scoped` (один на запрос/операцию), а в фоновых воркерах — `IServiceScopeFactory.CreateAsyncScope()` или `IDbContextFactory<T>`.
- **Выбор режима чтения внутри EF Core:**
  - `Select(x => new OrderDto(...))` — **лучший вариант**: тянет только нужные колонки (попадает в покрывающий индекс) и автоматически отключает трекинг;
  - `AsNoTracking()` (в режиме без отслеживания изменений — префикс As в LINQ/EF означает смену способа трактовки запроса без его немедленного выполнения) — для read-only сущностей без снимков в памяти;
  - `AsNoTrackingWithIdentityResolution()` — когда читаем граф без трекинга, но хотим дедуплицировать одинаковые родительские сущности в памяти.

## 2. Инфраструктурный слой (`src/Infrastructure`): границы Clean Architecture и `DbContext`

В каждом микросервисе **CommerceFlow** решение разделено на три жёстких зоны:
- **`src/Core` (Domain & Application):** агрегаты, Value Objects (`Money`, `OrderId`), смарт-энумы и интерфейсы (`IOrderRepository`, `ICheckoutUnitOfWorkFactory`). Ядро зависит только от `ProductsFlow.Kernel.Domain` и **не имеет ссылок на EF Core, Npgsql или ASP.NET Core**.
- **`src/Infrastructure`:** реализации `DbContext`, маппинги `IEntityTypeConfiguration<T>`, миграции, репозитории, Outbox/Inbox-таблицы и `Inject.cs` с регистрацией DI.
- **`src/Hosts`:** API и фоновые воркеры — только композиция DI, конфиги и запуск хоста.

За чистотой границ на каждом `dotnet test` следят **Architecture Guardrails** (`OrderArchitectureTests.cs`, `CatalogStep5HostsTests.cs`): проверяют отсутствие ссылок из Domain на EF Core, отсутствие доступа read-воркеров к Write `DbContext`, и собирают полный DI-граф с `ValidateScopes = true, ValidateOnBuild = true`.

```csharp
// Реальный шаблон из backend/services/Order/.../Persistence/OrderDbContext.cs
public sealed class OrderDbContext(DbContextOptions<OrderDbContext> options) : DbContext(options)
{
    public DbSet<IdempotencyKeyRecord> IdempotencyKeys => Set<IdempotencyKeyRecord>();
    internal DbSet<OrderRow> Orders => Set<OrderRow>();
    internal DbSet<SagaCommandRow> SagaCommands => Set<SagaCommandRow>();

    // Подключает FOR UPDATE / SKIP LOCKED расширения для PostgreSQL (EFCore.PostgresExtensions)
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.UseQueryLocks();

    // Все маппинги хранятся в Persistence/Configurations/*.cs — домен чистый (без [Table]/[Key])
    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(OrderDbContext).Assembly);
}
```

```csharp
// IEntityTypeConfiguration<T>: явное сопоставление таблиц, колонок, Value Objects и индексов
internal sealed class OrderConfiguration : IEntityTypeConfiguration<OrderRow>
{
    public void Configure(EntityTypeBuilder<OrderRow> builder)
    {
        builder.ToTable("orders");
        builder.HasKey(order => order.Id);
        builder.Property(order => order.Id).HasColumnName("id");
        builder.Property(order => order.Status).HasColumnName("status");
        builder.Property(order => order.SagaStep).HasColumnName("saga_step");
        // Для агрегатов с оптимистической блокировкой:
        // builder.Property(x => x.Version).HasColumnName("version").IsConcurrencyToken();
    }
}
```

## 3. Физическая изоляция БД и контекстов (Bulkhead) + Пулирование `DbContext`

- **Две физически раздельные БД и два `DbContext` внутри одного сервиса `Order`:**
  1. `OrderDbContext` → **`order-db`** (корзины, заказы, `idempotency_keys`, команды саги);
  2. `OrderSagaDbContext` → **`order-saga-db`** (состояние MassTransit Saga в схеме `order_saga` + собственный MassTransit Consumer/Bus Outbox/Inbox).
  Благодаря этому ежесекундный поллинг и строковые блокировки `OrderSagaTimeoutWorker` (фоновый воркер таймаутов саги — Worker отвечает за цикл опроса (Singleton), а Dispatcher выполняет одну итерацию внутри Scoped-контекста) / MassTransit Outbox **не конкурируют** с клиентским API за пул соединений и дисковый I/O.
- **Database-per-Service:** в платформе выделены изолированные экземпляры PostgreSQL 18 по доменам и отдельный MS SQL Server 2022 для Event Store каталога — отказ или всплеск нагрузки одного домена не кладёт соседние пулы.
- **Пулирование контекстов (`AddPooledDbContextFactory`) и общий `NpgsqlDataSource` (корневой пул подключений PostgreSQL (Singleton) — владеет физическими TCP-сокетами и кэшем подготовленных запросов):**
  - В `Order.Infrastructure/Inject.cs` регистрируется **Singleton** `NpgsqlDataSource`, поверх которого работает `AddDbContextFactory<OrderDbContext>`;
  - В `Catalog.Infrastructure/Inject.cs` используется `AddPooledDbContextFactory<CatalogDbContext>` (сбрасывает и переиспользует инстансы контекста, экономя аллокации при высоком RPS; важно не хранить пользовательское состояние в полях пулируемого контекста без сброса!).

## 4. Highload-тюнинг EF Core, PostgreSQL 18 и подавление SQL-шума

1. **Подавление SQL-шума в логах (Zero-Allocation под 20 000 RPS):**
   На всех хостах платформы в Helm/Compose и конфигах жёстко зафиксировано:
   ```json
   "Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command": "Warning"
   ```
   По результатам нагрузочного отчёта `LOADTEST_REPORT.md`, без этого флага только два сервиса на холостом поллинге (`support-api` 121 МБ + `order-saga-worker` 70 МБ) перемалывали ~190 МБ Gen0 каждые 6 минут. Перевод категории в `Warning` срезает **70–85% холостых аллокаций** и **~90% паразитного трафика в Grafana Loki**.

2. **`fillfactor = 80..85` (HOT-обновления) и агрессивный per-table `autovacuum` (системный ID транзакции создания версии строки в PostgreSQL — используется как бесплатный токен оптимистической блокировки (IsRowVersion)):**
   В миграциях (`003_highload_versions_and_autovacuum.sql` для партиций `inventory` и `CatalogReadModelAutovacuumTuning.cs` для витрины) задаются `fillfactor = 80` / `85` и пониженный `autovacuum_vacuum_scale_factor = 0.01..0.03`:
   ```sql
   -- 20% свободного места на 8 КБ странице → HOT-обновления без перезаписи B-Tree индексов!
   ALTER TABLE inventory SET (
       fillfactor = 80,
       autovacuum_vacuum_scale_factor = 0.02,
       autovacuum_vacuum_threshold = 100,
       autovacuum_analyze_scale_factor = 0.01
   );

   -- Частичные (filtered) индексы Outbox: воркер и retention-чистка не сканируют историю
   CREATE INDEX IF NOT EXISTS ix_outbox_messages_unpublished_age
       ON outbox_messages (occurred_at, id) WHERE published_at IS NULL;
   CREATE INDEX IF NOT EXISTS ix_outbox_messages_published_retention
       ON outbox_messages (published_at, id) WHERE published_at IS NOT NULL;
   ```

3. **Трёхфазный Checkout (транзакция 2–3 мс) + `Leased Outbox` с частичной фиксацией префикса:**
   - Сетевой gRPC-запрос цен к `Catalog` всегда идёт **до** открытия SQL-транзакции; сама транзакция в `OrderDbContext` открывается только на 2–3 мс для атомарной проверки `cart_version` (версия корзины — монотонный счётчик для оптимистической проверки, что состав корзины не изменился до Checkout), записи `Idempotency-Key` (ключ идемпотентности — защищает от дублей при ретраях; суффикс _v2 в fingerprint_v2 позволяет бесшовно мигрировать алгоритм хеширования) с HMAC-отпечатком (`CheckoutFingerprintV2` (криптографический отпечаток параметров Checkout версии 2 — слово Fingerprint точнее Hash, а V2 закладывает безопасную миграцию формата)), создания заказа и вставки в `outbox_messages` (таблица исходящих сообщений (Outbox) — почтовая метафора Outbox/Inbox сразу задаёт направление потока и гарантию доставки).
   - Фоновый `OutboxPublisher` (`ILeasedOutbox` (публикатор исходящих сообщений — Publisher читает пачку из Outbox и доставляет в брокер; префикс Leased в ILeasedOutbox означает работу по временной аренде без долгой SQL-транзакции)) берёт пачку через `FOR UPDATE SKIP LOCKED` (PG) / `UPDLOCK, READPAST` (MS SQL), **закрывает транзакцию захвата** на время публикации в брокер, а при обрыве соединения или `SIGTERM` (стандартный HTTP-заголовок задержки перед повтором — сообщает клиенту точное окно ожидания при 429 Too Many Requests) в блоке `finally` с `PartialFlushTimeout = 5s` фиксирует **только фактически подтверждённый брокером префикс пакета** (`leases.CompleteAsync(leaseId, completed, ...)`), минимизируя дубли.

## 5. N+1, `AsSplitQuery`, `ExecuteUpdate`/`ExecuteDelete`, PreSync-миграторы и отказ от `EF InMemory`

- **N+1 и Cartesian Explosion:** три `.Include()` на коллекции 1:N раздувают результат до декартова произведения (`20 × 10 = 200` строк на один заказ). Лечение — проекция `.Select(...)` либо `.AsSplitQuery()` (помня о компромиссе: между отдельными `SELECT` на `Read Committed` нет единого снимка без транзакции `Repeatable Read`).
- **`ExecuteUpdateAsync` (выполнить прямой SQL UPDATE/DELETE минуя Change Tracker — глагол Execute подчёркивает мгновенный запуск в БД) / `ExecuteDeleteAsync` (прямой массовый DELETE в БД минуя Change Tracker — не загружает миллионы строк в RAM ради RemoveRange):** выполняют массовый SQL напрямую в БД без загрузки сущностей в Change Tracker (если сущности уже были в трекере — вызовите `ChangeTracker.Clear()`).
- **PreSync Migrator Jobs (запрет `Database.Migrate()` в API):** миграции вынесены в отдельные одноразовые хосты (`order-migrator`, `catalog-migrator`, `inventory-migrator`, `identity-migrator`), запускаемые как Kubernetes PreSync Job с флагом `--rm`. Учётная запись мигратора имеет права **DDL**, а рабочий `DbContext` API-подов ограничен правами **DML** (принцип наименьших привилегий + отсутствие гонки 10 стартующих подов).
- **Категорический запрет `EF InMemory` в пользу `Testcontainers`:** `UseInMemoryDatabase()` скрывает реальное поведение SQL-транзакций, блокировок `FOR UPDATE SKIP LOCKED`, `UNIQUE`-индексов и миграций. В CommerceFlow интеграционные тесты поднимают реальные контейнеры **PostgreSQL 18** и **MS SQL Server 2022**.

## 6. EF Core vs Dapper: практическая матрица выбора

| Сценарий | Что выбираем | Почему |
| --- | --- | --- |
| Запись доменных агрегатов, саги MassTransit, транзакции с Outbox | **EF Core 10** | Единый Unit of Work, трекинг изменений, типизированные миграции, защита инвариантов. |
| Витрина чтения, Keyset-курсоры, `SKIP LOCKED`, `jsonb_to_recordset`, отчёты | **Dapper / `NpgsqlCommand`** | Нулевой overhead Change Tracker, полный контроль над SQL-планом, хинтами и CTE. |
| Гибрид в одном сервисе (CQRS) | **EF Core (Write) + Dapper/ReadStore (Read & Outbox)** | Чистый домен на записи + предсказуемый p99 на 20 000 RPS. |

## 7. Как это выглядит в БД (пример строк)

Таблица `order_saga.order_saga_states` (физически изолированная `order-saga-db`) и `outbox_messages` (`ILeasedOutbox` с `lease_id` (идентификатор/срок временной аренды — суффикс _until чётко задаёт верхнюю границу времени владения пачкой)):

| Таблица | Ключ | Статус / Версия | Ключевые поля Highload |
| --- | --- | --- | --- |
| `order_saga_states` | `a1b2…01` | `AwaitingPayment` (`xmin`/lock) | Изолирована в `order-saga-db`, не мешает `order-db` |
| `outbox_messages` | `40912` | `published_at IS NULL` | `lease_id = '9f1c…'`, `attempts = 0` (индекс `WHERE published_at IS NULL`) |
| `inventory_p0` | `sku-442` | `version = 18` | `fillfactor = 80` (HOT updates), `autovacuum_vacuum_scale_factor = 0.02` |

## 8. Код в проекте ProductsFlow

- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Persistence/OrderDbContext.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Persistence/OrderDbContext.cs) — Write `DbContext` с `UseQueryLocks()` и автоматической загрузкой `IEntityTypeConfiguration<T>`.
- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Persistence/Configurations/OrderConfiguration.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Persistence/Configurations/OrderConfiguration.cs) — явный Fluent API маппинг без загрязнения домена атрибутами EF.
- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Inject.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Inject.cs) — физически отдельный `OrderSagaDbContext` (`order-saga-db`) с `ConcurrencyMode.Pessimistic` и MassTransit EF Outbox.
- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Infrastructure/Inject.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Infrastructure/Inject.cs) — `AddPooledDbContextFactory<CatalogDbContext>` + Scoped-фасад поверх пула контекстов.
- [`backend/libs/ProductsFlow.Kernel.Platform/Outbox/OutboxPublisher.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Platform/Outbox/OutboxPublisher.cs) — `ILeasedOutbox` и частичная фиксация подтверждённого префикса пакета в `finally`.
- [`backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Infrastructure/Migrations/003_highload_versions_and_autovacuum.sql`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Infrastructure/Migrations/003_highload_versions_and_autovacuum.sql) — `fillfactor = 80`, `autovacuum_vacuum_scale_factor = 0.02` и фильтрованные индексы Outbox.
- [`backend/services/Order/src/Hosts/ProductsFlow.Order.Host.Migrator/Program.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Hosts/ProductsFlow.Order.Host.Migrator/Program.cs) — изолированный PreSync-мигратор (DDL отдельно от DML API).

## 9. Развёрнутый рассказ для интервью (~5 минут)

> **1. Разделение EF Core 10 (Write) и Dapper (Read) + изоляция БД (~1 мин).**
> «В нашем проекте CommerceFlow на .NET 10 мы используем EF Core строго по назначению — только для Write-моделей, соблюдения транзакционных инвариантов, миграций и Outbox/Inbox. На горячих чтениях витрины и проекций мы обходим Change Tracker через Dapper, `NpgsqlCommand` и денормализованные витрины в PostgreSQL, OpenSearch и MongoDB. При этом внутри сервиса заказов мы физически разнесли контексты и базы данных по принципу Bulkhead: `OrderDbContext` работает с `order-db`, а `OrderSagaDbContext` — с отдельной `order-saga-db`, чтобы поллинг MassTransit-саги не отбирал пул соединений и I/O у клиентского API».
>
> **2. Инфраструктурный слой, `AddPooledDbContextFactory` и чистый Domain (~1 мин).**
> «Доменный слой `src/Core` не знает про EF Core вообще — все маппинги таблиц, колонок и индексов лежат в `src/Infrastructure/Persistence/Configurations` через `IEntityTypeConfiguration<T>`. Для снижения аллокаций в Catalog мы используем `AddPooledDbContextFactory`, а в Order — `AddDbContextFactory` поверх общего Singleton `NpgsqlDataSource`. В фоновых воркерах никогда не инжектим `DbContext` напрямую в Singleton: открываем явный `IServiceScopeFactory.CreateAsyncScope()` на пачку, а архитектурные тесты и `ValidateOnBuild` (проверить зависимости при сборке контейнера — OnBuild фиксирует принцип fail-fast на старте, а не при первом запросе) ловят любые нарушения границ на CI».
>
> **3. 3-фазный Checkout и `Leased Outbox` с фиксацией префикса (~1 мин).**
> «Чтобы не сжигать пул соединений по закону Литтла, при Checkout мы выносим gRPC-запрос цен к Catalog за пределы SQL-транзакции. Транзакция через `OrderDbContext` держится всего 2–3 мс — ровно чтобы проверить `cart_version`, сохранить `Idempotency-Key` с HMAC-отпечатком, записать заказ и положить событие в `outbox_messages`. Дальше `OutboxPublisher` по паттерну `ILeasedOutbox` захватывает пачку через `FOR UPDATE SKIP LOCKED`, публикует в брокер уже вне транзакции БД, а если брокер оборвался на середине пакета — в блоке `finally` фиксирует только подтверждённый префикс».
>
> **4. Highload-тюнинг: `Database.Command: Warning`, `fillfactor = 80` и autovacuum (~1 мин).**
> «Две неочевидные, но мощные оптимизации в проде. Первая — мы жёстко перевели `Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command` в `Warning` на всех 19 хостах: один только этот флаг срезал 70–85% холостых Gen0-аллокаций и ~90% шума в Grafana Loki. Вторая — на горячих таблицах остатков `inventory` и витрины каталога мы накатили миграциями `fillfactor = 80..85` (резерв места на странице под HOT-обновления без перезаписи индексов), агрессивный per-table `autovacuum_vacuum_scale_factor = 0.01..0.03` и частичные индексы Outbox `WHERE published_at IS NULL` / `IS NOT NULL`».
>
> **5. PreSync-миграторы и запрет `EF InMemory` (~1 мин).**
> «Мы принципиально запрещаем `Database.Migrate()` при старте API-подов: миграции вынесены в отдельные контейнеры `*-migrator`, которые запускаются как K8s PreSync Jobs с правами DDL, пока сами API работают под урезанными DML-правами. И в тестах мы категорически отказались от `EF InMemory` — он не проверяет ни реальные транзакции, ни `SKIP LOCKED`, ни уникальные индексы. Вместо этого интеграционные тесты гоняют настоящие контейнеры PostgreSQL 18 и MS SQL Server 2022 через Testcontainers».

## 10. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `AddPooledDbContextFactory` | «Какие скрытые грабли есть у пулирования `DbContext`?» | Инстанс переиспользуется между запросами, поэтому нельзя хранить кастомное per-request состояние в полях контекста без гарантированного сброса; конструкторы с дополнительными Scoped-зависимостями тоже запрещены. |
| `fillfactor = 80` (HOT) | «Когда HOT-обновление в PostgreSQL НЕ сработает, даже если `fillfactor = 80`?» | Если `UPDATE` меняет хотя бы одну колонку, входящую в любой индекс (даже частичный), или если на 8 КБ странице всё же не хватило места. |
| `Leased Outbox` prefix flush | «Что случится, если воркер упал по OOM после публикации 20 сообщений, но до `finally`?» | Истечёт `lease_until`, другой воркер повторно возьмёт и опубликует эти 20 сообщений — поэтому консьюмеры всё равно обязаны быть идемпотентны (`command_inbox`), а prefix flush снижает долю дублей при штатных обрывах/shutdown. |
| `Database.Command: Warning` | «Как тогда расследовать медленные SQL-запросы в проде, если EF-логи выключены?» | Через OpenTelemetry-спаны `AddNpgsql()` (Tempo/Grafana), `pg_stat_statements` и `log_min_duration_statement` в самом PostgreSQL (логирует только реально медленные запросы > 100 мс). |
| `EF InMemory` vs `Testcontainers` | «Но ведь тесты на Testcontainers медленнее?» | Один контейнер PostgreSQL поднимается 1 раз на тест-коллекцию (`IClassFixture`/`ICollectionFixture`), а между тестами чистится схема или делается rollback; плюс быстрые unit + NetArchTest (< 2 сек) идут отдельным слоем пирамиды. |
