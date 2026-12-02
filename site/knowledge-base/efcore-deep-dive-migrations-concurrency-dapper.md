# EF Core глубоко: Change Tracker, миграции, конкурентность, N+1 и Dapper

Практический конспект уровня **Middle** по доступу к реляционным БД в .NET: жизненный цикл `DbContext`, тонкости `Change Tracker`, стратегии загрузки (`Include` / `AsSplitQuery` / проекции), массовые операции `ExecuteUpdate`/`ExecuteDelete`, оптимистическая конкурентность, безопасные миграции без даунтайма и честная граница между EF Core и Dapper.

## 1. `DbContext`, `Change Tracker` и режимы отслеживания

- **`DbContext` НЕ потокобезопасен:** нельзя разделять один экземпляр между `Task.WhenAll(...)` или регистрировать его как `Singleton` (классический Captive Dependency). В ASP.NET Core стандарт — `Scoped` (один на HTTP-запрос), а в `BackgroundService`/воркерах — `IDbContextFactory<AppDbContext>` на каждую единицу работы.
- **Как работает Change Tracker:** при чтении сущностей без `AsNoTracking()` EF Core кладёт каждую сущность в словарь идентичности (Identity Map) и сохраняет её **снимок (Snapshot)** исходных значений. При `SaveChangesAsync()` EF Core сравнивает текущие свойства со снимками (`DetectChanges` — O(N) по числу отслеживаемых объектов!) и генерирует `INSERT`/`UPDATE`/`DELETE`.
- **Выбор режима чтения:**
  - `AsNoTracking()` — для read-only запросов (быстрее и в разы меньше памяти в Gen0/Gen1).
  - `AsNoTrackingWithIdentityResolution()` — когда нужно читать граф без трекинга, но не плодить дубликаты одного и того же `Customer` на 500 заказах.
  - `Select(x => new OrderDto(...))` — **лучший вариант для чтения**: тянет из БД только нужные колонки (попадает в покрывающий индекс) и автоматически не включает трекинг.

## 2. N+1, декартово взрывание (`Include`) и `AsSplitQuery`

```csharp
// ПЛОХО: 1 запрос заказов + N запросов позиций (или раздутый Cartesian Explosion при 3 Include!)
var bad = await db.Orders
    .Include(o => o.Items)
    .Include(o => o.Payments)
    .ToListAsync(ct);

// ХОРОШО для чтения: плоская проекция (1 компактный SQL без Change Tracker)
var good = await db.Orders
    .Where(o => o.CustomerId == customerId)
    .Select(o => new OrderSummaryDto(o.Id, o.OrderNo, o.TotalAmount, o.Items.Count))
    .ToListAsync(ct);

// ХОРОШО для графа коллекций: AsSplitQuery (2 отдельных SQL вместо декартова произведения)
var graph = await db.Orders
    .AsSplitQuery()
    .Include(o => o.Items)
    .Include(o => o.Payments)
    .FirstOrDefaultAsync(o => o.Id == id, ct);
```

- **Cartesian Explosion:** если у заказа 20 позиций и 10 платежей, один `JOIN` вернёт `20 × 10 = 200` строк с повторением всех колонок заказа. `AsSplitQuery()` разбивает запрос на 2–3 отдельных SQL, но помните о компромиссе: между ними нет единого снимка без транзакции `Repeatable Read`.
- **Compiled Queries (`EF.CompileAsyncQuery`):** на сверхгорячих read-точках убирают накладные расходы на повторный разбор Expression Tree и генерацию SQL.

## 3. Массовые операции, `Savepoints`, наследование и Конкурентность

- **`ExecuteUpdateAsync` / `ExecuteDeleteAsync` (.NET 7+):** выполняют прямой SQL `UPDATE ... WHERE ...` / `DELETE ... WHERE ...` **без загрузки сущностей в память и без Change Tracker**. Идеально для retention-очистки Outbox/Idempotency, массового закрытия истёкших броней или обновления статусов.
- **Optimistic Concurrency (`[ConcurrencyCheck]` / `IsConcurrencyToken()` / `xmin` в PostgreSQL / `rowversion` в SQL Server):** при `SaveChangesAsync()` EF добавляет `WHERE id = @id AND version = @old_version`. Если затронуто `0 rows`, выбрасывается `DbUpdateConcurrencyException` → маппится в `409 Conflict` или безопасный ретрай.
- **Стратегии наследования (TPH vs TPT vs TPC):**
  - **TPH (Table-Per-Hierarchy, по умолчанию):** одна таблица + колонка `Discriminator` — самый быстрый вариант (нет `JOIN`), но nullable-колонки подклассов.
  - **TPT (Table-Per-Type):** по таблице на каждый класс — тяжёлые `JOIN` на каждый запрос (частый источник проблем производительности).
  - **TPC (Table-Per-Concrete-Type):** отдельная таблица на каждый конкретный класс — быстро при чтении конкретного типа, но `UNION ALL` при полиморфных запросах.
- **Миграции без даунтайма (Expand-and-Contract):** никогда не запускайте `db.Database.Migrate()` в `Program.cs` при старте 10 подов одновременно (гонка и блокировки!). Применяйте миграции отдельным шагом CI/CD (SQL-скрипт или Migration Bundle) и не делайте destructive `DROP COLUMN` в том же релизе, пока старые поды ещё читают эту колонку.

## 4. EF Core vs Dapper: практическая матрица выбора

| Сценарий | Что выбираем | Почему |
| --- | --- | --- |
| Запись доменных агрегатов, саги, транзакции с Outbox | **EF Core** | Единый Unit of Work, трекинг, типизированные миграции и защита от опечаток в колонках. |
| Тяжёлые аналитические выборки, оконные функции, `SKIP LOCKED`, пакетный batch | **Dapper** | Полный контроль над планом выполнения, hint-ами, zero-overhead маппинг, отсутствие генерации громоздкого SQL. |
| Гибрид в одном сервисе (CQRS) | **EF Core (Write) + Dapper (Read/Outbox)** | Лучшее из двух миров: чистый домен на записи и максимальная предсказуемость на горячем чтении. |

## 5. Как это выглядит в БД (пример строк)

Таблица `__EFMigrationsHistory` + таблица `order_sagas` (PostgreSQL — версионирование схемы и колонка `version` для оптимистической конкурентности):

| correlation_id | current_state | order_no | expected_amount | version | updated_at |
| --- | --- | --- | --- | --- | --- |
| `a1b2…01` | `AwaitingPayment` | ORD-2026-0412 | `9450000.00` | `3` | `2026-04-02 10:12:04Z` |
| `a1b2…02` | `Completed` | ORD-2026-0413 | `6200000.00` | `5` | `2026-04-02 10:12:19Z` |
| `a1b2…03` | `Compensating` | ORD-2026-0414 | `4800000.00` | `4` | `2026-04-02 10:12:41Z` |

## 6. Код в проекте ProductsFlow

- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Persistence/Configurations/IdempotencyKeyConfiguration.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Persistence/Configurations/IdempotencyKeyConfiguration.cs) — явная Fluent API-конфигурация индексов, ограничений и длин колонок в EF Core.
- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Persistence/OrderSagaMap.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Persistence/OrderSagaMap.cs) — маппинг состояния MassTransit Saga с токеном оптимистической конкурентности.
- [`backend/libs/ProductsFlow.Persistence.Postgres/EntityFramework/Configurations/CommandInboxRowConfiguration.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Persistence.Postgres/EntityFramework/Configurations/CommandInboxRowConfiguration.cs) — конфигурация таблицы Inbox с уникальным ключом дедупликации.
- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Persistence.SqlServer/Repositories/SqlServerProductRepository.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Persistence.SqlServer/Repositories/SqlServerProductRepository.cs) — пример прямого контролируемого SQL-доступа рядом с EF Core.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. Жизненный цикл `DbContext` и Change Tracker (~1 мин).**
> «При работе с EF Core я всегда начинаю с его главного ограничения: `DbContext` не потокобезопасен и хранит в себе Change Tracker со снимками всех загруженных сущностей. В вебе он живёт `Scoped` — строго один на HTTP-запрос, а в фоновых воркерах мы создаём отдельный экземпляр через `IDbContextFactory` на каждую пачку задач. На read-путях я никогда не оставляю трекинг включённым по умолчанию: либо проецирую запрос сразу через `.Select(...)` в плоский DTO (тогда EF тянет только нужные колонки и сам выключает трекинг), либо явно ставлю `AsNoTracking()`».
>
> **2. Борьба с N+1 и Cartesian Explosion (~1 мин).**
> «Две главные ловушки EF Core в проде — это N+1 и декартово размножение строк. N+1 возникает, когда внутри цикла по сущностям делаются ленивые подгрузки или отдельные запросы — лечится пакетными запросами `WHERE id IN (...)` или проекциями. А когда на одном запросе вешают три `.Include()` на разные коллекции, SQL-сервер умножает строки и перекачивает мегабайты дублей — здесь помогает либо отказ от загрузки полного графа в пользу проекции, либо `AsSplitQuery()`, если нужен именно полный агрегат. В ProductsFlow мы отдельно проверяли планы выполнения на каталоге и заменяли одиночные обращения на батч `GetCheckoutQuotesBatch`».
>
> **3. Массовые операции и Optimistic Concurrency (~1 мин).**
> «Для фоновых операций вроде очистки устаревших записей Outbox/Idempotency или пакетного обновления статусов в современном EF Core нельзя загружать тысячи строк в память ради цикла `RemoveRange` — используем `ExecuteDeleteAsync` и `ExecuteUpdateAsync`, которые отправляют один прямой SQL-запрос мимо Change Tracker. А для защиты от перезатирания чужих изменений на конкурентных обновлениях (как в `OrderSagaMap.cs`) используем токен конкурентности (`version` или `xmin`/`rowversion`): EF сам добавляет его в `WHERE`, и при `0 rows affected` бросает `DbUpdateConcurrencyException`, который мы осознанно обрабатываем как `409 Conflict`».
>
> **4. Безопасные миграции в Zero-Downtime CI/CD (~1 мин).**
> «В продакшене я никогда не вызываю `Database.Migrate()` из `Program.cs`: при раскатке нескольких реплик одновременно это создаёт гонку, блокировки таблиц и непредсказуемый старт. Миграции применяются отдельным контролируемым шагом пайплайна через idempotent SQL-скрипт или EF Migration Bundle, а несовместимые изменения схемы вроде удаления или переименования колонки всегда идут по паттерну Expand-and-Contract в два релиза».
>
> **5. Когда переходим на Dapper (~1 мин).**
> «Я не противопоставляю EF Core и Dapper — в CQRS они отлично дополняют друг друга. EF Core прекрасен на Write-стороне: сложные агрегаты, конфигурации индексов вроде `IdempotencyKeyConfiguration.cs`, единый Unit of Work с Outbox и миграции. Но там, где нужен тонкий контроль над SQL — `SELECT ... FOR UPDATE SKIP LOCKED` в Leased Outbox, сложные оконные функции, покрывающие индексы или горячие батч-выборки (как в `SqlServerProductRepository.cs`) — я без колебаний беру Dapper или чистый ADO.NET».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `DbContext` + `Task.WhenAll` | «Что случится, если запустить два `await db.Orders.FindAsync(...)` параллельно через `Task.WhenAll`?» | `InvalidOperationException: A second operation was started on this context instance` — `DbContext` однопоточный; для параллельных запросов нужны отдельные контексты из `IDbContextFactory`. |
| `ExecuteUpdateAsync` | «Обновляет ли `ExecuteUpdateAsync` сущности, которые уже загружены в `ChangeTracker`?» | Нет! Он бьёт напрямую в БД, и закэшированные в текущем `DbContext` сущности станут устаревшими (stale), если их не перечитать или не очистить трекер (`ChangeTracker.Clear()`). |
| `Global Query Filters` | «В чём плюсы и скрытые риски Soft Delete (`IsDeleted`) через `HasQueryFilter`?» | Плюс: единая защита от чтения удалённых строк. Риск: забыть включить `is_deleted = false` в частичные уникальные индексы БД и получить неожиданный `UniqueViolation` при пересоздании записи. |
| `DbContext Pooling` | «Чем `AddDbContextPool` отличается от `AddDbContext`?» | Переиспользует инстансы `DbContext` (сбрасывая состояние), экономя аллокации при высоком RPS; но нельзя хранить в полях контекста пользовательское состояние между запросами. |
| `Compiled Queries` / SQL-инъекции | «Можно ли словить SQL-инъекцию в `FromSqlInterpolated`?» | `FromSqlInterpolated($"SELECT ... WHERE id = {id}")` автоматически параметризует аргументы (безопасно), а `FromSqlRaw("... " + userInput)` — прямая уязвимость SQL Injection. |
