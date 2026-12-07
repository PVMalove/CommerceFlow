# EF Core 10 глубоко: DbContext, Infrastructure-слой, миграции, конкурентность и Dapper

Практический конспект уровня **Middle и Senior** по доступу к реляционным БД в .NET 10 на примере платформы **CommerceFlow (ProductsFlow)**. Разбираем жизненный цикл `DbContext`, пулирование через `AddPooledDbContextFactory` (фабрика, которая переиспользует инстансы контекста под нагрузкой и экономит аллокации Gen0), физическую изоляцию контекстов по принципу Bulkhead (`order-db` и `order-saga-db`), тюнинг логирования под 20 000 RPS, маппинги `IEntityTypeConfiguration<T>`, 3-фазный Checkout, `Leased Outbox` с частичной фиксацией префикса, `fillfactor = 80` для HOT-обновлений, PreSync-миграторы и запрет `EF InMemory`.

## 1. Чёткое разделение ответственности: EF Core 10 для записи против Dapper для чтения

- EF Core 10 в платформе работает только с Write-моделями. Контекст сохраняет агрегаты, проверяет транзакционные инварианты, управляет схемой через миграции и обслуживает Transactional Outbox и Inbox.
- Горячее чтение идёт в обход Change Tracker. Запросы витрины, поиска, курсорной пагинации и проекций выполняют Dapper, прямой `NpgsqlCommand` и денормализованные витрины в PostgreSQL, OpenSearch и MongoDB.
- `DbContext` не потокобезопасен. Нельзя передавать один экземпляр в параллельные задачи (`Task.WhenAll`) или регистрировать его как `Singleton` (ошибка Captive Dependency). В ASP.NET Core стандартный lifetime для контекста это `Scoped` (один на запрос или операцию), а фоновые воркеры открывают контекст через `IServiceScopeFactory.CreateAsyncScope()` или `IDbContextFactory<T>`.
- Выбор режима чтения внутри EF Core зависит от задачи:
  - Проекция через `Select` в DTO остаётся лучшим вариантом. Она тянет только нужные колонки, попадает в покрывающий индекс и автоматически отключает трекинг.
  - `AsNoTracking()` (режим без отслеживания изменений, где префикс `As` в LINQ и EF меняет способ выполнения запроса без его немедленного запуска) подходит для read-only сущностей, чтобы не хранить снимки в памяти.
  - `AsNoTrackingWithIdentityResolution()` помогает, когда нужно прочитать граф сущностей без трекинга, но дедуплицировать одинаковых родителей в памяти.

## 2. Инфраструктурный слой (`src/Infrastructure`): границы Clean Architecture и `DbContext`

В каждом микросервисе **CommerceFlow** решение разделено на три жёсткие зоны:

- `src/Core` (Domain и Application) содержит агрегаты, Value Objects (`Money`, `OrderId`), смарт-энумы и интерфейсы портов (`IOrderRepository`, `ICheckoutUnitOfWorkFactory`). Ядро зависит только от `ProductsFlow.Kernel.Domain` и не ссылается на EF Core, Npgsql или ASP.NET Core.
- `src/Infrastructure` содержит реализации `DbContext`, конфигурации `IEntityTypeConfiguration<T>`, миграции, репозитории, таблицы Outbox и Inbox, а также файл `Inject.cs` с регистрацией DI.
- `src/Hosts` включает API и фоновые воркеры. Этот слой отвечает только за композицию DI, конфигурацию и запуск хоста.

За чистотой границ на каждом `dotnet test` следят **Architecture Guardrails** (`OrderArchitectureTests.cs`, `CatalogStep5HostsTests.cs`). Они проверяют, что Domain не ссылается на EF Core, read-воркеры не получают доступ к Write `DbContext`, а полный DI-граф собирается с `ValidateScopes = true` и `ValidateOnBuild = true`.

```csharp
// Реальный шаблон из backend/services/Order/.../Persistence/OrderDbContext.cs
public sealed class OrderDbContext(DbContextOptions<OrderDbContext> options) : DbContext(options)
{
    // Таблица ключей идемпотентности для дедупликации повторных запросов Checkout.
    public DbSet<IdempotencyKeyRecord> IdempotencyKeys => Set<IdempotencyKeyRecord>();
    // Внутренние таблицы записи агрегата заказа и исходящих команд саги (скрыты от внешних сборок).
    internal DbSet<OrderRow> Orders => Set<OrderRow>();
    internal DbSet<SagaCommandRow> SagaCommands => Set<SagaCommandRow>();

    // Подключаем расширения FOR UPDATE / SKIP LOCKED для PostgreSQL (EFCore.PostgresExtensions).
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.UseQueryLocks();

    // Загружаем все классы IEntityTypeConfiguration<T> из Persistence/Configurations/*.cs,
    // чтобы доменные сущности оставались чистыми (без атрибутов [Table] и [Key]).
    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(OrderDbContext).Assembly);
}
```

```csharp
// IEntityTypeConfiguration<T>: явный Fluent API маппинг таблиц, колонок и токенов конкурентности
internal sealed class OrderConfiguration : IEntityTypeConfiguration<OrderRow>
{
    public void Configure(EntityTypeBuilder<OrderRow> builder)
    {
        // Явно фиксируем имя таблицы в snake_case, чтобы схема БД не зависела от рефакторинга имён C#.
        builder.ToTable("orders");
        // Первичный ключ агрегата.
        builder.HasKey(order => order.Id);
        // Явные имена колонок для предсказуемых SQL-запросов и индексов в PostgreSQL.
        builder.Property(order => order.Id).HasColumnName("id");
        builder.Property(order => order.Status).HasColumnName("status");
        builder.Property(order => order.SagaStep).HasColumnName("saga_step");
        // Для агрегатов с оптимистической блокировкой EF Core добавит проверку версии в WHERE:
        // builder.Property(x => x.Version).HasColumnName("version").IsConcurrencyToken();
    }
}
```

## 3. Физическая изоляция БД и контекстов (Bulkhead) и пулирование `DbContext`

Внутри одного сервиса `Order` работают две физически раздельные БД и два контекста:

1. `OrderDbContext` работает с базой **`order-db`** (корзины, заказы, `idempotency_keys`, команды саги).
2. `OrderSagaDbContext` работает с базой **`order-saga-db`** (состояние MassTransit Saga в схеме `order_saga`, а также собственный MassTransit Consumer и Bus Outbox/Inbox).

Благодаря такому разделению ежесекундный поллинг и строковые блокировки `OrderSagaTimeoutWorker` (фоновый Singleton-воркер таймаутов саги, который в цикле запускает Scoped-диспетчер на одну итерацию) и MassTransit Outbox не конкурируют с клиентским API за пул соединений и дисковый I/O.

Платформа следует принципу **Database-per-Service**. Каждый домен получает изолированный экземпляр PostgreSQL 18, а Event Store каталога вынесен в отдельный MS SQL Server 2022. Всплеск нагрузки или отказ в одном домене не роняет соседние пулы соединений.

Пулирование контекстов (`AddPooledDbContextFactory`) и общий `NpgsqlDataSource` (корневой Singleton-пул подключений PostgreSQL, который владеет физическими TCP-сокетами и кэшем подготовленных запросов) настроены под профиль нагрузки каждого сервиса:

- В `Order.Infrastructure/Inject.cs` регистрируется **Singleton** `NpgsqlDataSource`, поверх которого работает `AddDbContextFactory<OrderDbContext>`.
- В `Catalog.Infrastructure/Inject.cs` используется `AddPooledDbContextFactory<CatalogDbContext>`. Пул сбрасывает и переиспользует инстансы контекста, экономя аллокации при высоком RPS. При пулировании нельзя хранить пользовательское состояние в полях контекста без гарантированного сброса.

## 4. Highload-тюнинг EF Core, PostgreSQL 18 и подавление SQL-шума

1. **Подавление SQL-шума в логах (Zero-Allocation под 20 000 RPS).**
   На всех хостах платформы в Helm, Compose и конфигах закреплена настройка:
   ```json
   "Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command": "Warning"
   ```
   По результатам нагрузочного отчёта `LOADTEST_REPORT.md` без этого флага только два сервиса на холостом поллинге (`support-api` 121 МБ и `order-saga-worker` 70 МБ) создавали около 190 МБ аллокаций в Gen0 каждые 6 минут. Перевод категории в `Warning` срезает **70-85% холостых аллокаций** и около **90% паразитного трафика в Grafana Loki**.

2. **`fillfactor = 80..85` (HOT-обновления) и агрессивный per-table `autovacuum` (фоновый процесс очистки мёртвых версий строк в PostgreSQL).**
   Миграции `003_highload_versions_and_autovacuum.sql` (для партиций `inventory`) и `CatalogReadModelAutovacuumTuning.cs` (для витрины) задают `fillfactor = 80` или `85` и сниженный `autovacuum_vacuum_scale_factor = 0.01..0.03`:
   ```sql
   -- Оставляем 20% свободного места на каждой 8 КБ странице таблицы,
   -- чтобы частые UPDATE остатков проходили как HOT-обновления без перезаписи B-Tree индексов.
   ALTER TABLE inventory SET (
       fillfactor = 80,
       -- Запускаем autovacuum после изменения 2% строк (вместо стандартных 20%), чтобы таблица не раздувалась.
       autovacuum_vacuum_scale_factor = 0.02,
       -- Минимальный порог изменённых строк для старта очистки на небольших партициях.
       autovacuum_vacuum_threshold = 100,
       -- Обновляем статистику планировщика после изменения 1% строк для точных планов запросов.
       autovacuum_analyze_scale_factor = 0.01
   );

   -- Частичный индекс для воркера Outbox: содержит только ещё не опубликованные сообщения,
   -- поэтому поллинг читает крошечное дерево и игнорирует архивную историю.
   CREATE INDEX IF NOT EXISTS ix_outbox_messages_unpublished_age
       ON outbox_messages (occurred_at, id) WHERE published_at IS NULL;

   -- Частичный индекс для фоновой retention-чистки уже отправленных сообщений.
   CREATE INDEX IF NOT EXISTS ix_outbox_messages_published_retention
       ON outbox_messages (published_at, id) WHERE published_at IS NOT NULL;
   ```

3. **Трёхфазный Checkout (транзакция 2-3 мс) и `Leased Outbox` с частичной фиксацией префикса.**
   Сетевой gRPC-запрос цен к `Catalog` всегда выполняется до открытия SQL-транзакции. Сама транзакция в `OrderDbContext` открывается ровно на 2-3 мс. За это время сервис атомарно проверяет `cart_version` (монотонный счётчик версии корзины для оптимистической проверки, что её состав не изменился до Checkout), записывает `Idempotency-Key` (ключ идемпотентности против дублей при ретраях) с HMAC-отпечатком `CheckoutFingerprintV2` (криптографический отпечаток параметров Checkout версии 2, где суффикс V2 позволяет бесшовно мигрировать алгоритм хеширования), создаёт заказ и вставляет запись в `outbox_messages` (таблица исходящих сообщений).

   Фоновый `OutboxPublisher` на базе `ILeasedOutbox` (публикатор исходящих сообщений по временной аренде без долгой SQL-транзакции) захватывает пачку через `FOR UPDATE SKIP LOCKED` в PostgreSQL или `UPDLOCK, READPAST` в MS SQL. Затем он сразу закрывает транзакцию захвата и публикует сообщения в брокер. Если соединение с брокером оборвалось или пришёл `SIGTERM` (сигнал штатного завершения процесса от Kubernetes), блок `finally` с `PartialFlushTimeout = 5s` фиксирует через `leases.CompleteAsync` только подтверждённый брокером префикс пакета и сокращает число повторных доставок.

> **Главная ошибка:** держать транзакцию `DbContext` открытой во время сетевых вызовов (gRPC к Catalog, HTTP к шлюзу или публикации в брокер) и вызывать `Database.Migrate()` при старте API-подов. По закону Литтла долгая транзакция мгновенно исчерпывает пул соединений БД под нагрузкой, а одновременный `Database.Migrate()` из 10 реплик создаёт гонку DDL-блокировок и требует лишних прав в проде. Выносите сеть за границы транзакции и запускайте миграции отдельным PreSync Job.

## 5. N+1, `AsSplitQuery`, `ExecuteUpdate`/`ExecuteDelete`, PreSync-миграторы и отказ от `EF InMemory`

- Проблема N+1 и декартова взрыва (Cartesian Explosion) возникает, когда три вызова `Include` на коллекции 1:N раздувают выборку до `20 x 10 = 200` строк на один заказ. Это лечит проекция через `Select` либо `AsSplitQuery()`. У `AsSplitQuery()` есть компромисс: между отдельными `SELECT` на уровне `Read Committed` нет единого снимка данных, если не обернуть запрос в транзакцию `Repeatable Read`.
- `ExecuteUpdateAsync` (прямой SQL `UPDATE` в обход Change Tracker) и `ExecuteDeleteAsync` (прямой массовый `DELETE` в БД без загрузки миллионов строк в RAM ради `RemoveRange`) выполняют массовые изменения напрямую в БД. Если сущности уже попали в трекер до вызова этих методов, очистите его через `ChangeTracker.Clear()`.
- PreSync Migrator Jobs полностью заменяют `Database.Migrate()` в API. Миграции вынесены в одноразовые хосты (`order-migrator`, `catalog-migrator`, `inventory-migrator`, `identity-migrator`), которые запускаются как Kubernetes PreSync Job с флагом `--rm`. Учётная запись мигратора получает права **DDL**, а рабочий `DbContext` API-подов ограничен правами **DML**. Это соблюдает принцип наименьших привилегий и убирает гонку 10 стартующих подов.
- В CommerceFlow действует запрет на `EF InMemory` в пользу `Testcontainers`. Метод `UseInMemoryDatabase()` скрывает реальное поведение SQL-транзакций, блокировок `FOR UPDATE SKIP LOCKED`, ограничений `UNIQUE` и миграций. Интеграционные тесты платформы поднимают реальные контейнеры **PostgreSQL 18** и **MS SQL Server 2022**.

## 6. EF Core против Dapper: практическая матрица выбора

| Сценарий | Что выбираем | Почему |
| --- | --- | --- |
| Запись доменных агрегатов, саги MassTransit, транзакции с Outbox | **EF Core 10** | Даёт единый Unit of Work, трекинг изменений, типизированные миграции и защиту инвариантов. |
| Витрина чтения, Keyset-курсоры, `SKIP LOCKED`, `jsonb_to_recordset`, отчёты | **Dapper / `NpgsqlCommand`** | Убирает накладные расходы Change Tracker и даёт полный контроль над SQL-планом, хинтами и CTE. |
| Гибрид в одном сервисе (CQRS) | **EF Core (Write) + Dapper/ReadStore (Read и Outbox)** | Сохраняет чистый домен на записи и предсказуемый p99 при 20 000 RPS. |

## 7. Как это выглядит в БД (пример строк)

Таблица `order_saga.order_saga_states` (физически изолированная `order-saga-db`), `outbox_messages` (`ILeasedOutbox` с `lease_id` и сроком аренды `lease_until`, где суффикс `_until` задаёт верхнюю границу владения пачкой) и партиция `inventory_p0`:

| Таблица | Ключ | Статус / Версия | Ключевые поля Highload |
| --- | --- | --- | --- |
| `order_saga_states` | `a1b2…01` | `AwaitingPayment` (`xmin`/lock) | Изолирована в `order-saga-db`, не мешает `order-db` |
| `outbox_messages` | `40912` | `published_at IS NULL` | `lease_id = '9f1c…'`, `attempts = 0` (индекс `WHERE published_at IS NULL`) |
| `inventory_p0` | `sku-442` | `version = 18` | `fillfactor = 80` (HOT updates), `autovacuum_vacuum_scale_factor = 0.02` |

## 8. Код в проекте ProductsFlow

- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Persistence/OrderDbContext.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Persistence/OrderDbContext.cs): Write `DbContext` с `UseQueryLocks()` и автоматической загрузкой `IEntityTypeConfiguration<T>`.
- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Persistence/Configurations/OrderConfiguration.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Persistence/Configurations/OrderConfiguration.cs): явный Fluent API маппинг без загрязнения домена атрибутами EF.
- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Inject.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Inject.cs): физически отдельный `OrderSagaDbContext` (`order-saga-db`) с `ConcurrencyMode.Pessimistic` и MassTransit EF Outbox.
- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Infrastructure/Inject.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Infrastructure/Inject.cs): `AddPooledDbContextFactory<CatalogDbContext>` и Scoped-фасад поверх пула контекстов.
- [`backend/libs/ProductsFlow.Kernel.Platform/Outbox/OutboxPublisher.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Platform/Outbox/OutboxPublisher.cs): `ILeasedOutbox` и частичная фиксация подтверждённого префикса пакета в `finally`.
- [`backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Infrastructure/Migrations/003_highload_versions_and_autovacuum.sql`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Infrastructure/Migrations/003_highload_versions_and_autovacuum.sql): `fillfactor = 80`, `autovacuum_vacuum_scale_factor = 0.02` и фильтрованные индексы Outbox.
- [`backend/services/Order/src/Hosts/ProductsFlow.Order.Host.Migrator/Program.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Hosts/ProductsFlow.Order.Host.Migrator/Program.cs): изолированный PreSync-мигратор (права DDL отделены от DML API).

## 9. Развёрнутый рассказ для интервью (~5 минут)

> **1. Разделение EF Core 10 (Write) и Dapper (Read) + изоляция БД (~1 мин).**
> «В проекте CommerceFlow на .NET 10 мы применяем EF Core строго по назначению: для Write-моделей, транзакционных инвариантов, миграций и Outbox/Inbox. На горячих чтениях витрины и проекций код обходит Change Tracker через Dapper, `NpgsqlCommand` и денормализованные витрины в PostgreSQL, OpenSearch и MongoDB. Внутри сервиса заказов мы физически разнесли контексты и базы по принципу Bulkhead: `OrderDbContext` работает с `order-db`, а `OrderSagaDbContext` работает с отдельной `order-saga-db`. Благодаря этому поллинг MassTransit-саги не отбирает пул соединений и дисковый I/O у клиентского API».
>
> **2. Инфраструктурный слой, `AddPooledDbContextFactory` и чистый Domain (~1 мин).**
> «Доменный слой `src/Core` ничего не знает про EF Core. Все маппинги таблиц, колонок и индексов лежат в `src/Infrastructure/Persistence/Configurations` через `IEntityTypeConfiguration<T>`. Для снижения аллокаций в Catalog мы используем `AddPooledDbContextFactory`, а в Order подключаем `AddDbContextFactory` поверх общего Singleton `NpgsqlDataSource`. Фоновые воркеры никогда не принимают `DbContext` напрямую в Singleton: на каждую пачку они открывают явный `IServiceScopeFactory.CreateAsyncScope()`. Архитектурные тесты и `ValidateOnBuild` (проверка зависимостей при сборке контейнера по принципу fail-fast на старте, а не при первом запросе) ловят любые нарушения границ на CI».
>
> **3. Трёхфазный Checkout и `Leased Outbox` с фиксацией префикса (~1 мин).**
> «Чтобы не сжигать пул соединений по закону Литтла, при Checkout мы выносим gRPC-запрос цен к Catalog за пределы SQL-транзакции. Транзакция в `OrderDbContext` держится ровно 2-3 мс. За это время сервис проверяет `cart_version`, сохраняет `Idempotency-Key` с HMAC-отпечатком, записывает заказ и кладёт событие в `outbox_messages`. Дальше `OutboxPublisher` по паттерну `ILeasedOutbox` захватывает пачку через `FOR UPDATE SKIP LOCKED`, закрывает транзакцию и публикует в брокер. Если брокер оборвался на середине пакета, блок `finally` фиксирует только подтверждённый префикс».
>
> **4. Highload-тюнинг: `Database.Command: Warning`, `fillfactor = 80` и autovacuum (~1 мин).**
> «Две неочевидные оптимизации дали огромный эффект в проде. Во-первых, мы перевели `Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command` в `Warning` на всех 19 хостах. Один этот флаг срезал 70-85% холостых Gen0-аллокаций и около 90% шума в Grafana Loki. Во-вторых, на горячих таблицах остатков `inventory` и витрины каталога мы накатили миграциями `fillfactor = 80..85` (резерв места на странице под HOT-обновления без перезаписи индексов), агрессивный per-table `autovacuum_vacuum_scale_factor = 0.01..0.03` и частичные индексы Outbox с условиями `WHERE published_at IS NULL` и `IS NOT NULL`».
>
> **5. PreSync-миграторы и запрет `EF InMemory` (~1 мин).**
> «Мы запрещаем `Database.Migrate()` при старте API-подов. Миграции вынесены в отдельные контейнеры `*-migrator`, которые запускаются как Kubernetes PreSync Jobs с правами DDL, пока сами API работают под урезанными DML-правами. В тестах мы полностью отказались от `EF InMemory`, потому что он не проверяет реальные транзакции, `SKIP LOCKED` и уникальные индексы. Интеграционные тесты гоняют настоящие контейнеры PostgreSQL 18 и MS SQL Server 2022 через Testcontainers».

## 10. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `AddPooledDbContextFactory` | «Какие скрытые грабли есть у пулирования `DbContext`?» | Инстанс переиспользуется между запросами, поэтому нельзя хранить кастомное per-request состояние в полях контекста без гарантированного сброса. Конструкторы с дополнительными Scoped-зависимостями также запрещены. |
| `fillfactor = 80` (HOT) | «Когда HOT-обновление в PostgreSQL НЕ сработает, даже если `fillfactor = 80`?» | Если `UPDATE` меняет хотя бы одну колонку, входящую в любой индекс (даже частичный), либо если на 8 КБ странице всё же не хватило места. |
| `Leased Outbox` prefix flush | «Что случится, если воркер упал по OOM после публикации 20 сообщений, но до `finally`?» | Срок `lease_until` истечёт, и другой воркер повторно возьмёт и опубликует эти 20 сообщений. Консьюмеры всё равно обязаны быть идемпотентны (`command_inbox`), а prefix flush снижает долю дублей при штатных обрывах и shutdown. |
| `Database.Command: Warning` | «Как тогда расследовать медленные SQL-запросы в проде, если EF-логи выключены?» | Через OpenTelemetry-спаны `AddNpgsql()` (Tempo и Grafana), `pg_stat_statements` и `log_min_duration_statement` в самом PostgreSQL, который логирует только реально медленные запросы длиннее 100 мс. |
| `EF InMemory` vs `Testcontainers` | «Но ведь тесты на Testcontainers медленнее?» | Один контейнер PostgreSQL поднимается один раз на тест-коллекцию (`IClassFixture` или `ICollectionFixture`), а между тестами чистится схема или делается rollback. Быстрые unit-тесты и NetArchTest (< 2 сек) идут отдельным слоем пирамиды. |
