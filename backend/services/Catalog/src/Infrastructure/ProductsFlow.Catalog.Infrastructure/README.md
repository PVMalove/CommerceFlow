# ProductsFlow.Catalog.Infrastructure — Памятка слоя (Переходный PostgreSQL-адаптер)

> **Архитектурный статус (паттерн Strangler Fig):** переходный адаптер хранения **PostgreSQL** для микросервиса `Catalog`, сохраняемый в полностью рабочем и отрефакторенном состоянии до **Шага 5 (API + Workers)**, когда хосты `Host.Api`, `Host.Migrator`, `Host.OwnerWorker` и `Host.OutboxWorker` будут переключены на целевой write-адаптер [`ProductsFlow.Catalog.Persistence.SqlServer`](../ProductsFlow.Catalog.Persistence.SqlServer/README.md) и выделенную Read-Model БД [`ProductsFlow.Catalog.ReadModel.Postgres`](../ProductsFlow.Catalog.ReadModel.Postgres/README.md).
>
> При этом **весь C#-код данного модуля приведён к тому же High-Throughput Enterprise стандарту**, что и целевые адаптеры Шага 4: пулируемая фабрика контекстов `AddPooledDbContextFactory`, `EF.CompileAsyncQuery`, `[JsonSerializable]` Source Generation (устранён критический баг с пересозданием `JsonSerializerOptions` на каждый scope!), прямой конструктор Unit of Work без рефлексии `ActivatorUtilities` и узкий ISP-читатель `PostgresProductImageReader`.

---

## Структура слоя

```text
ProductsFlow.Catalog.Infrastructure/
├── Inject.cs                                              # AddCatalogInfrastructure: AddPooledDbContextFactory + IProductImageReader + Singleton ProductEventCodec
├── CatalogOperationContext.cs                             # Вынесенный из DbContext контекст инициатора (ActorUserId, TraceContext)
├── Persistence/
│   ├── CatalogDbContext.cs                                # Stateless DbContext (без OnConfiguring — совместим с AddPooledDbContextFactory!)
│   ├── CatalogDbContextFactory.cs                         # IDesignTimeDbContextFactory для EF CLI (.UseNpgsql().UseQueryLocks())
│   ├── Models/                                            # ProductRow, ProductImageRow, ProductAuditRow, OwnerRow, ProcessedIdentityEventRow
│   ├── Configurations/                                    # EF Core Fluent API для существующей схемы PostgreSQL
│   └── Migrations/                                        # Существующие миграции PostgreSQL (сохранены без слома интеграционных тестов!)
├── EventSourcing/
│   ├── PostgresProductEventJsonContext.cs                 # [JsonSerializable] Source Generator (0 рефлексии и 0 new JsonSerializerOptions per scope!)
│   ├── ProductEventCodec.cs                               # Stateless Source-Gen кодек событий товара (обратно совместим с CatalogOperationContext?)
│   ├── ProductEventData.cs / ProductEventStateData.cs     # Версионированный внутренний конверт SchemaVersion = 1 (decimal Price)
│   ├── ProductProjection.cs                               # Маппинг ProductRow <-> ProductState
│   └── CatalogProductEventMaintenance.cs                  # Импорт legacy-товаров (FOR UPDATE SKIP LOCKED) и пересборка витрины из истории
├── Transactions/
│   ├── PostgresCatalogUnitOfWork.cs                       # Граница ACID-транзакции с защитой от двойного отката и возвратом контекста в пул
│   └── PostgresCatalogUnitOfWorkFactory.cs                # Прямая сборка UoW из IDbContextFactory без IServiceScope и без ActivatorUtilities!
└── Repositories/
    ├── PostgresProductRepository.cs                       # FOR UPDATE + EF.CompileAsyncQuery + Event Store + Outbox + Audit (0 лишнего LINQ)
    ├── PostgresProductImageReader.cs                      # Узкий ISP-читатель IProductImageReader поверх пулируемого IDbContextFactory
    ├── PostgresProductListQuery.cs                        # Двунаправленный keyset PostgreSQL через EF.Functions.GreaterThan(ValueTuple)
    ├── PostgresOwnerReadModel.cs                          # Атомарный ExecuteUpdateAsync + EF.CompileAsyncQuery
    ├── PostgresProductAuditReader.cs                      # EF.CompileAsyncQuery (IAsyncEnumerable) для потокового чтения аудита
    └── PostgresProcessedIdentityEventRepository.cs        # Transactional Inbox (processed_messages_pkey) + EF.CompileAsyncQuery
```

---

## Жёсткие правила слоя

1. **Совместимость со схемой миграций PostgreSQL на время перехода:** существующие миграции и тип колонки `products.price` (`double precision`) в этом переходном модуле **сознательно не меняются**, чтобы весь существующий набор Testcontainers-интеграционных тестов (`CatalogPersistenceIntegrationTests`, `CatalogHttpApiIntegrationTests`, `ProductEventSourcingIntegrationTests`, `EventStoreConcurrencyIntegrationTests`) оставался 100% зелёным вплоть до переключения хостов на Шаге 5. В целевых модулях [`Catalog.Persistence.SqlServer`](../ProductsFlow.Catalog.Persistence.SqlServer/README.md) (`DECIMAL(18,2)`) и [`Catalog.ReadModel.Postgres`](../ProductsFlow.Catalog.ReadModel.Postgres/README.md) (`NUMERIC(18,2)`) и в самом `ProductEventStateData` уже используется точный `decimal`.
2. **Stateless `CatalogDbContext` для пулинга:** вызов `.UseQueryLocks()` перенесён из `CatalogDbContext.OnConfiguring` в `Inject.cs` и `CatalogDbContextFactory.cs`, чтобы `AddPooledDbContextFactory<CatalogDbContext>` мог безопасно переиспользовать контексты без ошибки EF Core.
3. **Никакой рефлексии на горячем пути:** запрещены `ActivatorUtilities.CreateInstance` в `BeginAsync` и создание `new JsonSerializerOptions(...)` внутри `Scoped`-сервисов.
4. **Единый порядок блокировок:** при `forUpdate: true`, `SaveAsync` и `RebuildAsync` всегда сначала блокируется строка `products` (`FOR UPDATE`), затем заголовок потока `event_streams` (`FOR UPDATE`).

---

## Теоретическая основа слоя

### 1. Паттерн Strangler Fig: зачем рефакторить переходный адаптер, если мы переходим на MS SQL Server

В реальной enterprise-миграции переключение БД редко происходит за один «большой взрыв» (Big Bang):
- Пока хосты (`Host.Api`, `Host.OwnerWorker`, `Host.OutboxWorker`, `Host.Migrator`) ещё привязаны к `Catalog.Infrastructure`, а целевые адаптеры Шага 4 (`Catalog.Persistence.SqlServer`, `Catalog.ReadModel.Postgres`, `Catalog.Search`, `Catalog.Storage`) уже собраны и протестированы, переходный модуль продолжает обслуживать текущий CI-конвейер и интеграционные тесты.
- Приведение `Catalog.Infrastructure` к единому инженерному стандарту (DbContext Pooling, Source-Gen JSON, `EF.CompileAsyncQuery`, `IProductImageReader`) служит сразу двум целям:
  1. Устраняет реальные скрытые дефекты производительности, оставшиеся от старой реализации (см. разбор ниже).
  2. Делает переходный и целевой PostgreSQL-код единым образцом для остальных **5 микросервисов платформы** (`Identity`, `Inventory`, `Order`, `Payment`, `Support`), которые **остаются на PostgreSQL навсегда**!

### 2. Разбор критического дефекта производительности, устранённого при рефакторинге (`new JsonSerializerOptions()` в Scoped-сервисе!)

В исходной версии `ProductEventCodec` был зарегистрирован как `Scoped` и содержал поле экземпляра:
```csharp
// ❌ Скрытый убийца CPU и памяти (было до рефакторинга):
public sealed class ProductEventCodec(CatalogOperationContext operation)
{
    private readonly JsonSerializerOptions options = new(JsonSerializerDefaults.Web) { ... };
}
```
**Что происходило под капотом `System.Text.Json` на КАЖДОЙ транзакции Unit of Work:**
- Внутри каждого экземпляра `JsonSerializerOptions` хранится **собственный внутренний кэш рефлексивных метаданных (`JsonTypeInfo`)** для всех сериализуемых типов.
- Поскольку `options` создавался заново внутри `Scoped`-сервиса, на **каждом `BeginAsync()`** `System.Text.Json` заново сканировал через Reflection конструкторы, свойства и атрибуты `ProductEventData` и `ProductEventStateData`, генерировал делегаты сериализации и строил внутренний словарь метаданных — а через 5 миллисекунд выбрасывал всё это в GC!
- Это одна из самых коварных и дорогостоящих проблем производительности в реальных .NET-сервисах (официально выделена в документации Microsoft как критический антипаттерн `SYSLIB` / STJ).

**Как исправлено сейчас:**
- Создан compile-time Source Generator **[`PostgresProductEventJsonContext`](EventSourcing/PostgresProductEventJsonContext.cs)** с `RespectRequiredConstructorParameters = true` и `RespectNullableAnnotations = true`.
- `ProductEventCodec` стал **stateless `Singleton`** в DI (при сохранении обратно совместимого конструктора `ProductEventCodec(CatalogOperationContext? operation = null)` для существующих тестов).
- Результат: **0 пересозданий `JsonSerializerOptions`, 0 runtime-рефлексии и 0 аллокаций метаданных** на каждый запрос!

### 3. Ликвидация `IServiceScope` + `ActivatorUtilities.CreateInstance` в `PostgresCatalogUnitOfWorkFactory`

В исходной версии каждый `BeginAsync()` выполнял:
1. `scopeFactory.CreateAsyncScope()` — выделял новый DI-контейнер области (`ServiceProviderEngineScope`) и словарь отслеживаемых disposable-сервисов.
2. `ActivatorUtilities.CreateInstance<PostgresCatalogUnitOfWork>(...)` — на **каждой транзакции** запускал рефлексивный подбор конструктора и резолвинг 6 аргументов из DI!

После рефакторинга [`PostgresCatalogUnitOfWorkFactory`](Transactions/PostgresCatalogUnitOfWorkFactory.cs):
1. Берёт готовый контекст из пула **`IDbContextFactory<CatalogDbContext>`** (`AddPooledDbContextFactory`).
2. Собирает граф репозиториев и `PostgresCatalogUnitOfWork` прямым `new` без рефлексии и без создания `IServiceScope`.
3. При `DisposeAsync()` транзакция закрывается, а `CatalogDbContext` **возвращается обратно в пул EF Core**.
4. При этом для совместимости с `Host.Migrator`, `CatalogProductEventMaintenance` и интеграционными тестами, которые резолвят `CatalogDbContext` напрямую из `IServiceScope`, в [`Inject.cs`](Inject.cs) добавлен тонкий scoped-фасад:
   ```csharp
   services.AddScoped(provider =>
       provider.GetRequiredService<IDbContextFactory<CatalogDbContext>>().CreateDbContext());
   ```
   Он автоматически берёт контекст из того же пула и возвращает его туда при закрытии scope!

### 4. Особенности PostgreSQL в этом адаптере (эталон для остальных 5 сервисов)

- **MVCC и `FOR UPDATE` / `FOR UPDATE SKIP LOCKED`:** через `Pandatech.EFCore.PostgresExtensions` (`.UseQueryLocks()`) запросы используют нативный `SELECT ... FOR UPDATE` при изменении товара и `FOR UPDATE SKIP LOCKED` при пакетном импорте legacy-записей в `CatalogProductEventMaintenance.ImportBatchAsync`.
- **Кортежный Keyset в PostgreSQL (`ValueTuple`):** в [`PostgresProductListQuery.cs`](Repositories/PostgresProductListQuery.cs) используется нативное сравнение кортежей PostgreSQL:
  ```csharp
  EF.Functions.GreaterThan(
      ValueTuple.Create(row.Price, row.Id),
      ValueTuple.Create(price, cursor.ProductId))
  ```
  Провайдер `Npgsql.EntityFrameworkCore.PostgreSQL` транслирует это напрямую в оптимальный SQL `(p.price, p.id) > (@price, @id)`, который использует составной B-Tree индекс без ветвления `OR`.
- **Обработка `23505` через `SAVEPOINT`:** `PostgresInsert.TryAddAsync` оборачивает вставку в `SAVEPOINT` (в PostgreSQL без `SAVEPOINT` ошибка уникальности переводит всю транзакцию в `25P02 current transaction is aborted`).

---

## Карта паттернов слоя

| Паттерн | Где реализован в коде | Зачем нужен |
|---|---|---|
| **Strangler Fig (Transitional Adapter)** | Весь проект `ProductsFlow.Catalog.Infrastructure` | Обеспечивает бесшовную миграцию на MS SQL Server + Read-Model без поломки существующих хостов и тестов. |
| **Pooled Unit of Work** | [`Transactions/PostgresCatalogUnitOfWork.cs`](Transactions/PostgresCatalogUnitOfWork.cs), [`PostgresCatalogUnitOfWorkFactory.cs`](Transactions/PostgresCatalogUnitOfWorkFactory.cs) | Изолирует ACID-транзакцию и переиспользует `CatalogDbContext` из пула без рефлексии. |
| **Interface Segregation (Narrow Reader)** | [`Repositories/PostgresProductImageReader.cs`](Repositories/PostgresProductImageReader.cs) | Даёт read-сценариям (`SearchProducts`) доступ только к чтению изображений из пулируемого контекста без write-транзакции. |
| **Versioned Event Codec (Source Gen)** | [`EventSourcing/ProductEventCodec.cs`](EventSourcing/ProductEventCodec.cs), [`PostgresProductEventJsonContext.cs`](EventSourcing/PostgresProductEventJsonContext.cs) | Сериализует/восстанавливает историю агрегата с 0 рефлексии и проверкой обязательных полей схемы. |
| **PostgreSQL Row-Value Keyset** | [`Repositories/PostgresProductListQuery.cs`](Repositories/PostgresProductListQuery.cs) | Использует нативное кортежное сравнение `(created_at, id)` / `(price, id)` для быстрого Index Scan. |
| **Batch Legacy Import (`SKIP LOCKED`)** | [`EventSourcing/CatalogProductEventMaintenance.cs`](EventSourcing/CatalogProductEventMaintenance.cs) | Безопасно импортирует исторические товары пачками без блокировки живого трафика. |

---

## Конструкции C# и внутреннее устройство .NET в этом слое

### 1. `AddPooledDbContextFactory<T>` + `OnConfiguring` конфликт в EF Core
В EF Core при включённом пулинге (`AddPooledDbContextFactory` / `AddDbContextPool`) метод `DbContext.OnConfiguring` **не должен модифицировать `DbContextOptions`**, иначе EF Core выбрасывает `InvalidOperationException` (так как пул разделяет один зафиксированный внутренний `IServiceProvider` для всех экземпляров).
- Перенос `.UseQueryLocks()` в лямбду `AddPooledDbContextFactory<CatalogDbContext>(options => options.UseNpgsql(connectionString).UseQueryLocks())` и в `CatalogDbContextFactory` сделал `CatalogDbContext` 100% stateless и пригодным для пулинга.
- Дополнительно обратите внимание на тип возврата расширения: `UseQueryLocks()` возвращает базовый `DbContextOptionsBuilder` (не generic), поэтому в `CatalogDbContextFactory` конфигурация вызывается пошагово на переменной `var optionsBuilder = new DbContextOptionsBuilder<CatalogDbContext>()` до чтения `optionsBuilder.Options`.

### 2. Предкомпилированные запросы (`EF.CompileAsyncQuery`) во всех точечных чтениях
Скомпилированные делегаты добавлены в:
- `PostgresProductImageReader.GetByIdCompiled`
- `PostgresProductRepository.GetImageByProductIdCompiled` и `ProductExistsCompiled`
- `PostgresOwnerReadModel.GetByUserIdCompiled`
- `PostgresProductAuditReader.GetByProductCompiled` (потоковый `IAsyncEnumerable<ProductAuditRow>`)
- `PostgresProcessedIdentityEventRepository.GetByMessageIdCompiled`

Это устраняет повторную аллокацию деревьев `Expression<Func<...>>` и поиск в `CompiledQueryCache` на каждом вызове.

### 3. Устранение лишних LINQ-аллокаций на горячих путях
- В `ProductEventCodec.Restore`: `stream.Events.Where((row, index) => row.Version != index + 1L).Any()` (лишний проход + замыкание + итератор) заменён проверкой `if (record.Version != index + 1L)` прямо внутри основного цикла `for`.
- В `PostgresProductRepository.PersistAsync`: `product.Changes.Where(...).ToArray()` заменён `for`-циклом с ленивым списком.
- В `PostgresProductAuditReader.GetByProductAsync` и `PostgresProductListQuery.ExecuteAsync`: убраны `.Select(...).ToArray()` в пользу прямого заполнения целевой коллекции/массива.

---

## Антипаттерны, которые мы рассмотрели и осознанно НЕ взяли (и исправили в этом слое!)

| Антипаттерн | В чём скрытая опасность | Что используем вместо него |
|---|---|---|
| **`new JsonSerializerOptions()` внутри `Scoped`-сервиса (было в старом `ProductEventCodec`)** | На каждый запрос/транзакцию заново строится кэш рефлексивных метаданных `JsonTypeInfo` — колоссальная трата CPU и мусор в GC. | Compile-time Source Generator [`PostgresProductEventJsonContext`](EventSourcing/PostgresProductEventJsonContext.cs) + `Singleton ProductEventCodec`. |
| **`ActivatorUtilities.CreateInstance` + `CreateAsyncScope` на каждый `BeginAsync` (было в старом `Factory`)** | Runtime-рефлексия и аллокация DI-scope на каждую транзакцию БД. | Пулируемая фабрика `IDbContextFactory<CatalogDbContext>` + прямой `new PostgresCatalogUnitOfWork(...)`. |
| **Изменение опций внутри `DbContext.OnConfiguring` при пулинге** | Ломает `AddPooledDbContextFactory` исключением `InvalidOperationException` в рантайме. | Конфигурация `.UseNpgsql().UseQueryLocks()` строго в фабрике DI и design-time фабрике. |
| **Отсутствие `RespectRequiredConstructorParameters` в Event Store JSON** | Повреждённое событие без поля `price` или `isActive` тихо десериализуется как `0m`/`false`. | Явные флаги `RespectRequiredConstructorParameters = true` и `RespectNullableAnnotations = true` в `[JsonSourceGenerationOptions]`. |
| **Двойной `RollbackAsync()` после успешного `CommitAsync()`** | Падает исключением при повторном обращении к уже завершённой транзакции. | Флаг `completed` в [`PostgresCatalogUnitOfWork`](Transactions/PostgresCatalogUnitOfWork.cs), делающий `RollbackAsync` безопасным. |
| **Слом существующих миграций PostgreSQL до завершения переключения хостов** | Роняет интеграционные тесты в CI раньше, чем хосты готовы к MS SQL Server. | Стратегия Strangler Fig: схема PostgreSQL заморожена на переходный период, а весь новый DDL (`DECIMAL(18,2)`) живёт в целевых проектах. |
