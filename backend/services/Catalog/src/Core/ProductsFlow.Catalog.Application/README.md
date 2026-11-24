# ProductsFlow.Catalog.Application — Памятка слоя

Прикладной слой (**Use Cases / CQRS**) микросервиса `Catalog`. Координирует авторизацию, границы транзакций (`ICatalogUnitOfWorkFactory`), доменные агрегаты и политики, потоковую загрузку изображений, поиск OpenSearch и выделенную кросс-сервисную Read-Model БД.

## Структура слоя

```text
libs/ProductsFlow.Kernel.Platform/
├── Cqrs/                                                # Общие CQRS-контракты для всех 6 микросервисов (без MediatR)
│   ├── ICommand.cs                                      # Маркер команды без тела ответа (UnitResult<DomainError>)
│   ├── ICommand.Generic.cs                              # Маркер команды с ответом (Result<TResponse, DomainError>)
│   ├── IQuery.cs                                        # Маркер запроса (Result<TResponse, DomainError>)
│   ├── ICommandHandler.cs                               # Handle(TCommand, CancellationToken) — без Async и без = default
│   ├── ICommandHandler.Generic.cs                       # Handle(TCommand, CancellationToken) -> Result<TResponse, DomainError>
│   └── IQueryHandler.cs                                 # Handle(TQuery, CancellationToken) -> Result<TResponse, DomainError>
└── Validation/                                          # Мост FluentValidation <-> Domain Value Objects / DomainError
    ├── FluentValidationExtensions.cs                    # MustBeValueObject(...) и WithDomainError(...) через CustomState (0 сериализации)
    └── FluentValidationResultMapper.cs                  # Маппинг ValidationFailure -> DomainError / DomainErrorList

services/Catalog/src/Core/ProductsFlow.Catalog.Application/
├── Inject.cs                                            # Модульная DI-регистрация + Scrutor Scan + 3-слойный Decorate
├── Abstractions/                                        # Узкие интерфейсы внешних адаптеров (ISP, без суффикса Port)
│   ├── IIdentityGateway.cs                              # HTTP-шлюз проверки пользователя/администратора в Identity
│   ├── IProductListQuery.cs                             # Запрос keyset-списка витрины (decimal? MinPrice/MaxPrice)
│   ├── IProductImageUrlBuilder.cs                       # ValueTask<string> BuildPresignedUrlAsync(...) (0 аллокаций Task!)
│   ├── IProductImageStorage.cs                          # Stream-загрузка и удаление объектов в S3/MinIO (0 LOH)
│   ├── IProductSearchReader.cs                          # Узкий интерфейс чтения OpenSearch (под Redis-декоратор)
│   ├── IProductSearchIndexer.cs                         # Запись документов/tombstone и статусов владельцев в OpenSearch
│   ├── IProductSearchReindexer.cs                       # Полная переиндексация поиска
│   ├── IOwnerSearchStateStore.cs                        # Локальное состояние владельца для SearchWorker
│   ├── ICatalogProductCardReader.cs                     # Чтение выделенной кросс-сервисной PostgreSQL Read-Model БД
│   └── ICatalogProductCardProjector.cs                  # Проекция событий Catalog/Identity/Inventory/Order в Read-Model БД
├── Authorization/
│   ├── CatalogActor.cs                                  # Текущий пользователь + Bearer-токен
│   ├── IdentityRole.cs                                  # Обычный enum ролей (User, Admin) вместо магических строк
│   ├── IdentityUser.cs                                  # Профиль пользователя из Identity
│   └── ProductAuthorizer.cs                             # RequireActiveUserAsync, RequireOwnerOrAdminAsync, IsAdminAsync
├── Decorators/                                          # 3-слойный конвейер Scrutor: Logging → Metrics → Validation → Handler
│   ├── CatalogApplicationLog.cs                         # [LoggerMessage] Source Generator (0 боксинга)
│   ├── CatalogApplicationMetrics.cs                     # System.Diagnostics.Metrics.Meter + TagList (низкая кардинальность)
│   ├── Validation{Command,UnitCommand,Query}HandlerDecorator.cs
│   ├── Metrics{Command,UnitCommand,Query}HandlerDecorator.cs
│   └── Logging{Command,UnitCommand,Query}HandlerDecorator.cs
├── Errors/
│   └── CatalogApplicationErrors.cs                      # Именованные фабрики прикладных ошибок (совместимые коды контракта)
├── Pagination/
│   ├── CatalogCursorCodec.cs / ICatalogCursorCodec.cs   # SIMD SearchValues + stackalloc + Utf8JsonReader/Writer (decimal)
│   ├── SearchCursorCodec.cs / ISearchCursorCodec.cs     # search_after курсор OpenSearch + ResolveSort
│   ├── SearchCursor.cs / SearchSortOption.cs            # Значимый курсор и обычный enum сортировок поиска
│   └── CatalogCursorErrors.cs
├── Products/                                            # Базовые сценарии агрегата Product (плоская группировка)
│   ├── Commands/                                        # Create (+ Validator), Update (+ Validator), Activate, Deactivate, Delete (decimal Price)
│   ├── Queries/                                         # GetProduct, ListProducts (+ Validator), GetProductAudit, GetCheckoutQuote (+ Validator)
│   ├── ProductView.cs / ProductViewMapper.cs            # Представление карточки (decimal Price + опциональный ImageUrl)
│   └── CheckoutQuoteView.cs / CheckoutPriceConverter.cs # Котировка в копейках (делегирует ProductPrice.ToKopecks)
├── Images/                                              # Сценарии изображений (S3/MinIO)
│   ├── Commands/                                        # UpsertProductImage (+ Validator, Stream, защита seed/), DeleteProductImage
│   ├── Queries/                                         # GetProductImage
│   ├── ProductImageStorageOptions.cs                    # IOptionsMonitor<T> + ValidateDataAnnotations().ValidateOnStart()
│   ├── ProductImageUrlAttacher.cs                       # Батчевое обогащение URL (1 SQL-запрос + ValueTask<string>, без N+1)
│   └── ProductImageView.cs / ProductImageMutationView.cs
├── Search/                                              # Публичный поиск OpenSearch
│   ├── Queries/                                         # SearchProducts (+ Validator, узкие IProductSearchReader + IProductImageReader)
│   └── ProductSearchCriteria.cs / ProductSearchSnapshot.cs / ProductSearchTombstone.cs / OwnerSearchState.cs
├── ReadModels/                                          # Выделенная кросс-сервисная PostgreSQL Read-Model БД
│   ├── Queries/                                         # GetProductCard, ListProductCards (+ Validator) — 0 HTTP на публичном чтении!
│   ├── Projections/                                     # ProjectProductCatalogSnapshot, ProjectInventoryStock, ProjectOrderSales
│   └── CatalogProductCardRecord.cs / CatalogProductCardView.cs / ProductCardListCriteria.cs / CatalogProductCardSortOption.cs
└── OwnerProjection/                                     # Идемпотентная проекция событий Identity (Transactional Inbox)
    ├── IdentityEventKind.cs                             # Обычный enum вместо 6 строковых литералов событий
    ├── IdentityEventParser.cs                           # ReadOnlyMemory<byte>, лимит 64 КБ, MaxDepth = 16
    └── ApplyIdentityEventCommand.cs / ApplyIdentityEventHandler.cs / IdentityEventHeader.cs / OwnerProjectionChange.cs
```

## Жёсткие правила слоя

1. **Строгое направление зависимостей (DIP):** проект ссылается только на `ProductsFlow.Catalog.Domain`, `ProductsFlow.Catalog.Contracts`, `ProductsFlow.Kernel.Platform`, `Scrutor` и абстракции `Microsoft.Extensions.Logging` / `Options`. **Запрещены любые ссылки на `Infrastructure.*`, EF Core, Npgsql, SqlClient, RabbitMQ, AWSSDK.S3, OpenSearch или ASP.NET Core.**
2. **CQRS без `MediatR`:**
   - Каждый сценарий реализует `ICommandHandler<TCommand>`, `ICommandHandler<TCommand, TResponse>` или `IQueryHandler<TQuery, TResponse>` из `ProductsFlow.Kernel.Platform.Cqrs`.
   - Метод обработчика строго называется **`Handle`** (без суффикса `Async`), а последний параметр — **обязательный `CancellationToken cancellationToken`** (без `= default`, никогда не сокращать до `ct`).
   - Сквозные задачи (валидация, метрики, логирование) подключаются явным 3-слойным конвейером через **Scrutor** в [`Inject.cs`](Inject.cs): `Logging → Metrics → Validation → Handler`.
3. **Именование интерфейсов (ISP без шума):**
   - Узкие интерфейсы чтения и записи называются по роли (`IProductImageReader`, `IProductSearchReader`, `ICatalogProductCardReader`, `ICatalogProductCardProjector`, `IProductImageUrlBuilder`, `IProductImageStorage`) **без технического суффикса `Port`**.
   - I/O-методы адаптеров имеют суффикс `*Async` и опциональный `CancellationToken cancellationToken = default` в конце.
4. **Граница транзакций БД и сетевого I/O:**
   - Ни один обработчик не имеет права держать открытую транзакцию БД (`ICatalogUnitOfWork`) во время сетевого HTTP-вызова к `Identity` или потоковой загрузки файла в S3/MinIO.
5. **Деньги — только `decimal`:**
   - Все команды, запросы, критерии, курсоры и view-модели используют `decimal` (128-битная десятичная точность) вместо `double`.
6. **Модульная регистрация в `Inject.cs`:**
   - `AddCatalogApplication()` регистрирует базовые сценарии `Products` и `OwnerProjection` и вешает open-generic декораторы Scrutor;
   - `AddCatalogOwnerProjection()`, `AddCatalogImageUseCases()`, `AddCatalogSearchUseCases()`, `AddCatalogReadModelUseCases()` регистрируют и декорируют свои срезы независимо, чтобы каждый хост (API, OwnerWorker, SearchWorker) поднимал только нужные зависимости и проходил `ValidateOnBuild = true`.

---

## Теоретическая основа слоя

### 1. CQRS без MediatR: зачем разделять Command и Query
- **Command (Команда)** изменяет состояние системы через корень агрегата (`Product`) или проекцию Read-Model, открывает короткую транзакцию БД и возвращает либо `UnitResult<DomainError>`, либо минимальный результат мутации (`ProductView`, `ProductImageMutationView`).
- **Query (Запрос)** не меняет состояние, не создаёт событий и может читать из наиболее подходящего хранилища: проекции write-БД (`ListProducts`), OpenSearch (`SearchProducts`) или выделенной кросс-сервисной PostgreSQL Read-Model БД (`GetProductCard`, `ListProductCards`).
- **Отказ от `MediatR`:** в `MediatR` каждый вызов `ISender.Send(request)` ищет обёртку в `ConcurrentDictionary<Type, object>`, строит цепочку делегатов `RequestHandlerDelegate` и замыканий для `IPipelineBehavior`, маскируя реальные зависимости эндпоинта. Прямое внедрение `ICommandHandler<,>` / `IQueryHandler<,>` в Minimal API и воркеры делает зависимости прозрачными при `ValidateOnBuild = true`, а **Scrutor** собирает цепочку декораторов **один раз при старте процесса** — в рантайме выполняются обычные прямые вызовы методов.

### 2. Почему нельзя держать транзакцию БД поверх HTTP и S3
Если внутри `await using var unit = await transactions.BeginAsync(...)` выполнить сетевой HTTP-запрос к `identity-service` или загрузку файла 5 МБ в MinIO:
1. **Голодание пула соединений БД:** соединение удерживается в состоянии `idle in transaction` на всё время сетевой задержки (50–2000 мс вместо 2–5 мс). При всплеске трафика или замедлении `Identity` пул из 100 соединений мгновенно исчерпывается (`Timeout expired`), и падает даже чтение витрины.
2. **Блокировка строк (`FOR UPDATE` / `UPDLOCK`):** если предварительно взята пессимистичная блокировка товара, все параллельные операции с ним выстраиваются в очередь и ловят таймаут.
3. **Промоушен памяти в Gen 1 / Gen 2:** `Scoped`-граф транзакции (соединение, буферы, агрегат, state machine) вместо смерти в быстром Gen 0 за миллисекунды переживает несколько сборок Gen 0 и улетает в старшие поколения GC.

**Наш паттерн в мутирующих обработчиках (`Update`, `Activate`, `Deactivate`, `Delete`, `UpsertProductImage`, `DeleteProductImage`):**
1. Быстрое чтение владельца (`forUpdate: false`) и **немедленное закрытие** read-единицы (`await using (...) { ... }` — соединение возвращается в пул).
2. Проверка прав в `Identity` по HTTP (`ProductAuthorizer.RequireOwnerOrAdminAsync`) и/или загрузка бинарного потока в S3 **при 0 открытых транзакциях БД**.
3. Короткая write-транзакция: `BeginAsync` → `GetByIdAsync(forUpdate: true)` → повторная проверка актуального состояния → мутация агрегата → `SaveAsync` → `CommitAsync`.

### 3. Выделенная кросс-сервисная PostgreSQL Read-Model БД (микросервисная замена SQL View монолита)
В монолите экран карточки или каталога строился одной SQL-вьюшкой `CREATE VIEW v_product_cards AS SELECT ... JOIN users ... JOIN inventory ... JOIN orders ...`. В микросервисах базы данных физически изолированы (Database per Service), поэтому прямой `JOIN` невозможен, а синхронный HTTP fan-out (`Catalog → Identity + Inventory + Order`) на каждом запросе витрины создаёт **хрупкую распределённую монолитную связку**:
- суммарная латентность равна самому медленному сервису (`max(T_catalog, T_identity, T_inventory, T_order)`),
- падение `Order` (статистика продаж) или `Inventory` роняет открытие каталога,
- на странице из 20 карточек легко получить 60 межсервисных HTTP-запросов.

**Решение в `ProductsFlow` — Polyglot CQRS Read-Model БД (PostgreSQL):**
- **Write-сторона `Catalog`** (источник истины, Event Store + Outbox) живёт в MS SQL Server (реализуется на Шаге 4).
- **Read-сторона витрины (`catalog_product_cards`)** живёт в **выделенной БД PostgreSQL**, куда асинхронные проекторы складывают готовую денормализованную таблицу из 4 микросервисов:

| Микросервис-источник | Поля в `CatalogProductCardRecord` | Независимый Watermark (защита от out-of-order) |
|---|---|---|
| **`Catalog`** | `ProductId`, `Name`, `Description`, `Price`, `Category`, `Status`, `CreatedAtUtc`, `ImageS3Key`, `ImageUpdatedAtUtc` | `CatalogSearchRevision` (монотонный `int`) |
| **`Identity`** | `OwnerId`, `OwnerRole`, `OwnerIsActive` | `OwnerProjectionVersion` (монотонный outbox `long`) |
| **`Inventory`** | `AvailableStock`, `ReservedStock` (`IsInStock = AvailableStock > 0`) | `InventoryProjectionVersion` (монотонная версия `long`) |
| **`Order`** | `TotalSoldCount`, `LastSoldAtUtc` (`IsBestseller = TotalSoldCount >= 10`) | `OrderProjectionVersion` (монотонная версия `long`) |

**Как это работает при чтении и записи:**
- **Публичное чтение (`GetProductCardQueryHandler`, `ListProductCardsQueryHandler`):** делает **1 локальный SQL-запрос** к PostgreSQL Read-Model БД и подписывает `ImageUrl` локально на CPU через `ValueTask<string>` — **0 HTTP-вызовов** к `Identity`, `Inventory` и `Order`! Доступны нативные SQL-фильтры и сортировки по данным разных сервисов одновременно (`OnlyInStock = true`, `Sort = Popular`, `MinPrice..MaxPrice`, `Category`).
- **Независимые watermarks вместо глобальной версии:** события от `Inventory` и `Order` приходят по RabbitMQ независимо и могут переупорядочиваться или дублироваться (at-least-once). Хранение 4 отдельных версий в строке `catalog_product_cards` позволяет делать условный `UPDATE ... WHERE inventory_projection_version < @v` — устаревшее событие из `Inventory` безопасно игнорируется и никогда не затирает более свежие данные из `Catalog` или `Order`.
- **Честная граница Eventual Consistency:** витрина, карточки, фильтры «в наличии» и бестселлеры допускают секундную задержку проекции и читаются из PostgreSQL Read-Model БД. Критичные к точности в момент оплаты операции (например, `GetCheckoutQuoteQueryHandler` для создания заказа) продолжают обращаться к строго согласованному write-источнику и gRPC-контракту.

### 4. Разделение интерфейсов по ISP (`IProductImageReader` vs `IProductRepository`)
Обработчику публичного поиска `SearchProductsQueryHandler` нужно только пакетно прочитать `S3Key` картинок для найденных ID (`GetProductImagesByIdsAsync`). Если бы он зависел от всего `IProductRepository`, то получал бы доступ к методам записи агрегата (`AddAsync`, `SaveAsync`, `DeleteProductImageAsync`). Выделение узкого `IProductImageReader` (от которого наследуется `IProductRepository`) гарантирует на уровне типов, что read-обработчики физически не видят операций мутации и легко подменяются в тестах.

---

## `FluentValidation` и правильная DDD-интеграция: как это работает

### В чём конфликт «классического» `FluentValidation` с DDD
В обычном CRUD-приложении разработчики пишут правила прямо в валидаторе:
```csharp
// ❌ Наивный подход (нарушает DRY и DDD — «анемичная» размазанная валидация):
public class CreateProductValidator : AbstractValidator<CreateProductCommand>
{
    public CreateProductValidator()
    {
        RuleFor(x => x.Name).NotEmpty().Length(3, 100);     // Дубль ProductName!
        RuleFor(x => x.Category).NotEmpty().Length(3, 100); // Дубль ProductCategory!
        RuleFor(x => x.Price).GreaterThanOrEqualTo(0);      // Дубль ProductPrice!
    }
}
```
Чем это плохо в DDD:
1. **Расползание источника истины:** завтра бизнес изменит максимальную длину названия с `100` на `120` или минимальную цену — править придётся одновременно и в Domain VO, и во всех валидаторах (`Create`, `Update`, `Import`). Забыли одно место — получили тихое расхождение контрактов.
2. **Иллюзия защиты домена:** если команда приходит не через HTTP, а через RabbitMQ-воркер, gRPC, CLI-импорт или другой обработчик, а проверки живут только во `FluentValidation`, домен рискует создать невалидный агрегат.
3. **Потеря семантики ошибок:** стандартные строковые сообщения FluentValidation теряют доменные `Code` (`invalid_name`), `ErrorType` (`Validation` / `Problem`) и `InvalidField` (`name`).

### Что такое правильная DDD-интеграция `FluentValidation`
Правильная интеграция опирается на 4 принципа:

1. **Always-Valid Domain Model (Домен всегда защищает себя сам):**
   Value Objects (`ProductName`, `ProductCategory`, `ProductPrice`, `ImageContentType`, `ImageSizeBytes`) и агрегат `Product` остаются **единственным источником истины** бизнес-правил. Даже если кто-то вызовет `Product.Create(...)` напрямую без `FluentValidation`, создать невалидный товар невозможно.
2. **Двухуровневая валидация (Input/Boundary vs Domain State):**
   - **Граница входа (`FluentValidation` в `Validation*HandlerDecorator`):** быстрая синхронная проверка входного сообщения *до* БД, *до* HTTP-запросов в `Identity` и *до* S3. Собирает **все** ошибки полей сразу (`DomainErrorList`).
     - Для полей, которым соответствуют Domain VO → **делегирует проверку фабрике VO** через `MustBeValueObject(...)` (0 дублирования правил!).
     - Для чисто прикладных/транспортных ограничений, которых нет в Domain VO (`limit 1..100`, `after && before`, `minPrice <= maxPrice`, `Stream.CanRead`) → проверяет напрямую и привязывает `DomainError` через `WithDomainError(...)`.
   - **Состояние агрегата и внешние зависимости (внутри Handler + Domain):** правила, требующие загруженного состояния из БД или политик (`already_deactivated`, `product_deleted`, права владельца/администратора, `CheckoutEligibilityPolicy`), проверяются **только** внутри обработчика и агрегата, а **не** в `FluentValidation`.
3. **Единый источник правил через `MustBeValueObject(...)`:**
   ```csharp
   // ✅ Правильная DDD-интеграция (Products/Commands/CreateProductCommandValidator.cs):
   public sealed class CreateProductCommandValidator : AbstractValidator<CreateProductCommand>
   {
       public CreateProductCommandValidator()
       {
           RuleFor(command => command.Name).MustBeValueObject(ProductName.Create);
           RuleFor(command => command.Category).MustBeValueObject(ProductCategory.Create);
           RuleFor(command => command.Price).MustBeValueObject(ProductPrice.Create);
           RuleFor(command => command.Description)
               .NotNull()
               .WithDomainError(ProductErrors.InvalidProduct());
       }
   }
   ```
   В валидаторе **нет ни одной магической цифры** (`3`, `100`, `0m`) и **ни одного дублированного текста ошибки**: при изменении правила в `ProductName.Create` валидатор автоматически начинает применять новое правило.
4. **Передача `DomainError` через `ValidationFailure.CustomState` (без строковой сериализации):**
   В классическом подходе `CSharpFunctionalExtensions + FluentValidation` ошибку сериализуют в строку `WithMessage(error.Serialize())`, а в пайплайне парсят обратно через `DomainError.Deserialize(...)`. Мы избегаем лишних аллокаций и парсинга JSON: `MustBeValueObject` и `WithDomainError` кладут исходную ссылку `DomainError` напрямую в `ValidationFailure.CustomState`, а `FluentValidationResultMapper` забирает её обратно за O(1) простым `failure.CustomState is DomainError`.

### Пошаговый путь запроса через наш пайплайн

Разберём на примере команды `CreateProductCommand(actor, name: "ab", desc: "d", price: -10m, category: "x")`:

1. **Точка входа (Minimal API / Worker)** вызывает `ICommandHandler<CreateProductCommand, ProductView>.Handle(command, cancellationToken)`.
2. **`LoggingCommandHandlerDecorator`** (внешний слой Scrutor) фиксирует `Stopwatch.GetTimestamp()` и пишет Debug-лог через `[LoggerMessage]`.
3. **`MetricsCommandHandlerDecorator`** (средний слой) запускает измерение длительности для `Meter`.
4. **`ValidationCommandHandlerDecorator`** (внутренний слой перед Handler):
   - Синхронно (без `async`-машины!) вызывает `Validate(command)` у `Singleton`-валидатора `CreateProductCommandValidator`.
   - `RuleFor(x => x.Name).MustBeValueObject(ProductName.Create)` вызывает `ProductName.Create("ab")` → получает `Result.Failure(ProductErrors.InvalidName())` → добавляет `ValidationFailure { ErrorCode = "invalid_name", CustomState = DomainError }`.
   - Аналогично отрабатывают `ProductCategory.Create("x")` → `invalid_category` и `ProductPrice.Create(-10m)` → `invalid_price`.
   - `FluentValidationResultMapper.ToDomainError(failures)` извлекает все 3 `DomainError` из `CustomState` и собирает их в `DomainErrorList`.
   - Декоратор немедленно возвращает `Task.FromResult(Result.Failure<ProductView, DomainError>(errorList))`.
5. **Результат на выходе:**
   - **`CreateProductCommandHandler` даже не вызывался:** **0 запросов в БД**, **0 HTTP-вызовов в `Identity`**, **0 открытых транзакций**.
   - **`MetricsDecorator`** записал `catalog.cqrs.requests` с тегами `{ handler = "CreateProductCommand", kind = "command", outcome = "failure", error_type = "Validation" }`.
   - **`LoggingDecorator`** записал структурированный Warning с кодом ошибки и временем выполнения.
   - **Клиент** получил все 3 ошибки валидации сразу за один HTTP-запрос.
6. **Если команда валидна:** `failures` остаётся `null` (**0 аллокаций `List<ValidationFailure>`**), декоратор пробрасывает `return inner.Handle(command, cancellationToken)` без создания state machine, а внутри `CreateProductCommandHandler` доменная фабрика `Product.Create(...)` дополнительно гарантирует целостность агрегата (defense in depth).

### Сравнение 3 подходов к валидации в .NET

| Подход | Дублирование правил Domain VO | Знакомство для команды / экосистема | Производительность и аллокации |
|---|---|---|---|
| **1. Наивный `FluentValidation` (`.Length(3, 100)`, `Transient`, `MustAsync`)** | Высокое (правила живут в 2 местах и разъезжаются) | Высокое | Плохая: перекомпиляция Expression Trees на каждом запросе + гонки TOCTOU при `MustAsync` в БД |
| **2. Самописный `IRequestValidator<T>`** | Нет | Низкое (нестандартный велосипед, нет декларативного DSL `When`/`CascadeMode`) | Отличная, но бедный API и ручной шаблонный код |
| **3. `FluentValidation` + `MustBeValueObject` + `CustomState` + `Singleton` (выбран у нас)** | **Нулевое** (единый источник истины в Domain VO) | **Индустриальный стандарт .NET** | **Отличная:** Expression Trees компилируются 1 раз при старте, 0 строковой сериализации, 0 `async`-машины и 0 аллокаций списка на валидных запросах |

### 4 строгих правила написания валидаторов в `ProductsFlow`
1. **Никогда не дублируй инварианты Domain VO:** если в домене есть `ProductName`, `ProductCategory`, `ProductPrice`, `ImageContentType`, `ImageSizeBytes` — используй `MustBeValueObject(...)` или делегируй их `Create(...)` / константам (`MinBytes`, `MaxBytes`).
2. **Только `Singleton`-регистрация:** все `AbstractValidator<T>` должны быть stateless и регистрироваться через `WithSingletonLifetime()` / `TryAddEnumerable(ServiceDescriptor.Singleton<...>())`, чтобы Expression Trees компилировались один раз при старте процесса.
3. **Никаких обращений к БД и HTTP (`MustAsync`) внутри валидатора:** проверки существования товара, прав доступа или уникальности требуют транзакционного контекста и выполняются в обработчике/домене (иначе возникает гонка TOCTOU между проверкой и записью).
4. **Явная привязка контрактов ошибок:** каждое прикладное правило обязано указывать `.WithDomainError(...)` с кодом из `CatalogApplicationErrors` / `ProductErrors`, чтобы наружу никогда не утекали стандартные английские строки FluentValidation по умолчанию.

---

## Карта всех паттернов Application-слоя

| Паттерн | Где реализован в коде | Зачем нужен |
|---|---|---|
| **CQRS (Command Query Responsibility Segregation)** | `Kernel.Platform/Cqrs/*` + `Products/`, `Images/`, `Search/`, `ReadModels/` | Разделяет пути записи (строгие инварианты агрегата) и пути чтения (проекции, OpenSearch, кросс-сервисная Read-Model БД). |
| **Decorator Pipeline (Open-Generic + Scrutor)** | `Decorators/Logging*`, `Metrics*`, `Validation*` + `Inject.cs` | Подключает логирование, метрики и валидацию ко всем командам/запросам декларативно, не засоряя бизнес-хэндлеры и без `MediatR`. |
| **FluentValidation + `MustBeValueObject` (DDD)** | `Kernel.Platform/Validation/*` + `CreateProductCommandValidator`, `UpdateProductCommandValidator`, `ListProductsQueryValidator`, `GetCheckoutQuoteQueryValidator`, `UpsertProductImageCommandValidator`, `SearchProductsQueryValidator`, `ListProductCardsQueryValidator` | Индустриальный стандарт декларативной валидации на границе CQRS **без дублирования доменных правил**: делегирует проверку фабрикам Domain VO (`MustBeValueObject`), сохраняет `DomainError` напрямую в `CustomState` (0 строковой сериализации) и отсекает невалидные команды/запросы до БД и Identity. |
| **Unit of Work Orchestration** | Все командные хэндлеры `Products/Commands/*` и `Images/Commands/*` | Явно управляет жизненным циклом коротких транзакций, гарантируя автоматический откат при досрочном выходе и закрытие до сетевых вызовов. |
| **Batching / DataLoader (защита от N+1)** | `Images/ProductImageUrlAttacher.cs` | Заменяет `N` запросов картинок на странице одним батчевым вызовом `IProductImageReader.GetProductImagesByIdsAsync`. |
| **Materialized View / Cross-Service Read-Model** | `ReadModels/*` + `ICatalogProductCardReader` / `ICatalogProductCardProjector` | Заменяет монолитные SQL-вьюшки отдельной денормализованной PostgreSQL БД, собирающей данные из 4 микросервисов асинхронно. |
| **Per-Source Watermark / Idempotent Projection** | `CatalogProductCardRecord` (`*Version` / `SearchRevision`) + `ReadModels/Projections/*` | Защищает материализованную проекцию от дублей и out-of-order событий из нескольких независимых брокеров/сервисов. |
| **Transactional Inbox Orchestration** | `OwnerProjection/ApplyIdentityEventHandler.cs` | Идемпотентно применяет события `Identity` в одной транзакции с таблицей обработанных событий (`TryClaimAsync`). |
| **Criteria / Specification Object** | `Search/ProductSearchCriteria.cs`, `ReadModels/ProductCardListCriteria.cs` | Инкапсулирует фильтры, сортировку, лимит и курсор в единый неизменяемый `sealed record` вместо методов с 10 параметрами. |
| **Policy / Strategy Orchestration** | `ProductAuthorizer`, `ProductVisibilityPolicy`, `CheckoutEligibilityPolicy` | Хэндлер выступает тонким координатором и делегирует бизнес-решения чистым доменным политикам и сервису авторизации. |
| **Options Monitor Snapshot** | `ProductImageStorageOptions` (`IOptionsMonitor<T>`) в `ProductImageUrlAttacher`, `Upsert/Delete/GetProductImage`, `ReadModels` | Обеспечивает hot-reload настроек бакета и TTL без штрафа на каждый запрос и без чтения «половины старого / половины нового» конфига. |
| **Zero-Alloc Codec** | `Pagination/CatalogCursorCodec.cs`, `Pagination/SearchCursorCodec.cs` | Кодирует/декодирует курсоры на стеке с проверкой алфавита SIMD `SearchValues<char>`. |
| **Modular DI Composition** | `Inject.cs` (`AddCatalogApplication`, `AddCatalogOwnerProjection`, `AddCatalogImageUseCases`, `AddCatalogSearchUseCases`, `AddCatalogReadModelUseCases`) | Позволяет каждому хосту подключать только нужные срезы use-cases без двойного декорирования и без лишних инфраструктурных зависимостей. |

---

## Конструкции C# и внутреннее устройство .NET в этом слое

### 1. `async/await` State Machine (`IAsyncStateMachine`), `AsyncStateMachineBox` и async eliding
- В `Release`-сборке компилятор превращает каждый `async`-метод `Handle(...)` в **`struct <Handle>d__N : IAsyncStateMachine`**, полями которой становятся `this`, аргументы и локальные переменные, переживающие `await`.
- **Быстрый путь (0 аллокаций State Machine):** если до первого незавершённого `await` метод уже вернул результат (например, `ValidationDecorator` отклонил запрос или `ProductId.Create` вернул ошибку), структура остаётся на стеке и вообще не боксится в кучу.
- **Приостановка на реальном I/O:** когда `awaiter.IsCompleted == false`, CLR аллоцирует единый объединённый объект **`AsyncStateMachineBox<TResult, TStateMachine>`** в SOH (он одновременно является и возвращаемым `Task<T>`, и контейнером state machine), захватывает `ExecutionContext` (чтобы `Activity.Current` / `trace_id` OpenTelemetry перенёсся на новый поток после пробуждения) и **освобождает поток ThreadPool**.
- **Почему `Span<T>` / `ReadOnlySpan<T>` нельзя держать через `await`:** `Span<T>` — это `ref struct`, который может жить только на стеке потока. Поскольку поля `async` state machine при приостановке уезжают в кучу SOH, компилятор запрещает `Span<T>` через границу `await`. Для асинхронного парсинга (`IdentityEventParser`) используется `ReadOnlyMemory<byte>` (обычная `readonly struct`), а для потоков — `Stream`.
- **Ловушка пропуска `async/await` (Eliding):** возвращать `return inner.Handle(command, cancellationToken);` напрямую допустимо в тонком `Validation*HandlerDecorator` (там нет `using` и нет `try/catch` вокруг вызова). В `Logging*` и `Metrics*` декораторах, а также везде, где есть `await using var unit = ...` или `try/catch`, **обязателен `await`**: иначе `DisposeAsync()` выполнится *до* завершения задачи, а исключение пролетит мимо `catch`.

### 2. `Task<T>` vs `ValueTask<T>` и 4 правила безопасности
- `Task<T>` — ссылочный тип (~72 Б в SOH). На горячем пути, который в большинстве случаев завершается **синхронно**, создание `Task<T>` на каждый вызов даёт лишнее давление на Gen 0.
- `ValueTask<T>` — **`readonly struct`**, хранящая либо готовое значение `T`, либо ссылку на `Task<T>` / пулируемый `IValueTaskSource<T>`.
- **Где мы осознанно применяем `ValueTask<string>`:** в `IProductImageUrlBuilder.BuildPresignedUrlAsync(...)`! Подпись AWS SigV4 (HMAC-SHA256) вычисляется **локально на CPU без сетевого запроса**. На странице из 50 товаров в `ProductImageUrlAttacher` и `ListProductCardsQueryHandler` это экономит **50 аллокаций `Task<string>`** на каждый HTTP-запрос.
- **Где мы осознанно оставляем `Task<T>`:** во всех CQRS-обработчиках (`ICommandHandler`, `IQueryHandler`) и БД-портах, потому что они почти всегда выполняют реальный асинхронный сетевой I/O, а `Task<T>` проще, безопаснее и даёт меньший размер state machine.
- **4 строгих правила работы с `ValueTask<T>`:**
  1. Никогда не делать `await` одного `ValueTask` дважды (пулируемый `IValueTaskSource` после первого завершения уже может обслуживать другой запрос).
  2. Никогда не ожидать один `ValueTask` конкурентно из нескольких потоков (и не передавать в `Task.WhenAll` без явного `.AsTask()`).
  3. Никогда не вызывать `.GetAwaiter().GetResult()` до `IsCompleted == true`.
  4. Всегда потреблять `ValueTask` немедленно через `await` (как сделано в `ProductImageUrlAttacher` и `ListProductCardsQueryHandler`).

### 3. `CancellationToken` и защита от утечек `CancellationTokenSource`
- `CancellationToken` — 8-байтный `readonly struct`, передача по цепочке практически бесплатна.
- В контрактах `ICommandHandler.Handle` и `IQueryHandler.Handle` параметр `CancellationToken cancellationToken` **не имеет `= default`**: компилятор гарантирует, что каждый HTTP-эндпоинт, gRPC-метод и RabbitMQ-воркер явно пробрасывает `HttpContext.RequestAborted` или `stoppingToken`.
- При создании связанных токенов (`CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)`) **обязателен `using`**: иначе регистрация в долгоживущем родительском CTS удерживает дочерний CTS в памяти и приводит к утечке в Gen 2.

### 4. `ReadOnlySpan<char>`, SIMD `SearchValues<char>`, `stackalloc`, `Utf8JsonReader` и UTF-8 литералы (`"..."u8`)
Применены в [`Pagination/CatalogCursorCodec.cs`](Pagination/CatalogCursorCodec.cs) и [`Pagination/SearchCursorCodec.cs`](Pagination/SearchCursorCodec.cs):
- **`SearchValues<char>` (.NET 8+):** векторизованный поиск по допустимому алфавиту курсора через аппаратные **SIMD-инструкции (AVX2 / SSE4.1)** — проверяет 16–32 символа за такт вместо `token.Any(...)` с делегатом.
- **`stackalloc` (строго с проверкой верхней границы `<= 512` символов / `384` байт):** выделяет временные буферы сдвигом указателя стека `RSP` (0 аллокаций в куче). Никогда не использовать `stackalloc` с неконтролируемым размером от клиента (риск `StackOverflowException`).
- **`Utf8JsonReader` (`ref struct`) + `Utf8JsonWriter` + `ArrayBufferWriter<byte>`:** читает/пишет JSON напрямую по UTF-8 байтам без создания промежуточного `JsonDocument`, `object[]` боксинга и временных строк (`reader.ValueTextEquals("newest"u8)`, `reader.TryGetDecimal`, `reader.TryGetGuid`).
- **UTF-8 строковые литералы (`"newest"u8`):** компилятор размещает неизменяемые байты прямо в секции данных PE-файла — возврат `ReadOnlySpan<byte>` стоит **0 байт аллокаций** и не требует `Encoding.UTF8.GetBytes(...)`.

### 5. Потоковая передача `Stream` против LOH (≥ 85 КБ)
- В .NET объекты размером **≥ 85 000 байт** размещаются напрямую в **Large Object Heap (LOH)**, которая не уплотняется по умолчанию и очищается только при полной сборке Gen 2 GC.
- Изображение товара достигает **5 МБ** (`ImageSizeBytes.MaxBytes = 5 * 1024 * 1024`). Если передавать его как `byte[]`, каждая загрузка фото гарантированно фрагментирует LOH.
- Поэтому `UpsertProductImageCommand` и `IProductImageStorage.PutObjectAsync` принимают **`Stream`** + `long ContentLengthBytes` — адаптер S3/MinIO читает поток небольшими чанками без буферизации всего файла в LOH.

### 6. Scrutor `Scan` + `Decorate`, `FluentValidation` как `Singleton` и порядок «изнутри наружу»
- `services.Scan(...)` один раз при старте приложения сканирует сборку и регистрирует все `IValidator<>` (`FluentValidation`) строго как **`Singleton`** (а модульные срезы используют `TryAddEnumerable(ServiceDescriptor.Singleton<...>())`, исключая дубли при совместной регистрации).
  - **Почему `Singleton` критичен для `FluentValidation`:** `AbstractValidator<T>` в конструкторе строит и компилирует **Expression Trees** для каждого `RuleFor(...)`. Если зарегистрировать валидатор как `Transient` или `Scoped`, дерево выражений будет компилироваться на **каждом** HTTP-запросе, сжигая CPU и память Gen 0. Валидаторы полностью stateless и потокобезопасны — они обязаны жить как `Singleton`.
  - **Почему `CustomState` вместо `DomainError.Serialize()`:** расширения `MustBeValueObject` и `WithDomainError` передают объект `DomainError` напрямую через `ValidationFailure.CustomState`, избегая промежуточной сериализации/десериализации JSON-строк.
  - **Синхронный `Validate(request)` без `MustAsync`:** валидаторы не делают сетевых/БД-запросов, поэтому `Validation*HandlerDecorator` работает без `async`-машины и с ленивым `List<ValidationFailure>?` (0 аллокаций списка на валидных запросах).
- `services.Decorate(...)` переписывает фабрики в `ServiceDescriptor` при построении `IServiceProvider`: каждый следующий вызов `Decorate` оборачивает предыдущий **снаружи**:
  ```csharp
  // Регистрация в Inject.cs (изнутри наружу):
  services.Decorate(typeof(ICommandHandler<,>), typeof(ValidationCommandHandlerDecorator<,>)); // 1. Внутри (ближе к Handler)
  services.Decorate(typeof(ICommandHandler<,>), typeof(MetricsCommandHandlerDecorator<,>));    // 2. Посередине
  services.Decorate(typeof(ICommandHandler<,>), typeof(LoggingCommandHandlerDecorator<,>));    // 3. Снаружи (точка входа)
  // Итоговый путь запроса: Logging → Metrics → Validation → Handler
  ```
- Такой порядок принципиален: если `ValidationDecorator` отклоняет невалидный запрос, **метрики (`outcome=failure, error_type=Validation`) и структурный лог всё равно фиксируются**, а сам `Handler` (БД/HTTP/S3) даже не вызывается.
- Дополнительные срезы (`AddCatalogImageUseCases`, `AddCatalogSearchUseCases`, `AddCatalogReadModelUseCases`) используют закрытые `DecorateCommand<TCommand, TResponse>` / `DecorateQuery<TQuery, TResponse>`, чтобы не оборачивать повторно уже зарегистрированные базовые обработчики.

### 7. `[LoggerMessage]` Source Generator + `Stopwatch.GetTimestamp()`
- В [`Decorators/CatalogApplicationLog.cs`](Decorators/CatalogApplicationLog.cs) атрибут `[LoggerMessage]` генерирует на этапе компиляции строго типизированные методы, которые проверяют `logger.IsEnabled(level)` до любых действий и не упаковывают `double elapsedMs` в `object[]` (0 боксинга).
- `Stopwatch.GetTimestamp()` + `Stopwatch.GetElapsedTime(startedAt)` измеряют длительность через `long` на стеке вместо создания объекта `new Stopwatch()` в куче.

### 8. `System.Diagnostics.Metrics.Meter`, `TagList` и кардинальность метрик
- В [`Decorators/CatalogApplicationMetrics.cs`](Decorators/CatalogApplicationMetrics.cs) используются нативные инструменты .NET (`Counter<long>` `catalog.cqrs.requests` и `Histogram<double>` `catalog.cqrs.duration_ms`) без прямой зависимости от вендорского SDK OpenTelemetry.
- `TagList` — значимая структура на стеке (до 8 тегов без аллокации массива `KeyValuePair[]`).
- **Низкая кардинальность тегов:** допускаются только ограниченные множества (`handler`, `kind`, `outcome`, `error_type`). Запрещено класть в теги метрик `ProductId`, `UserId`, `Cursor`, `TraceId` или текст ошибки — это мгновенно взрывает количество временных рядов (time series explosion) и память Prometheus/OTel Collector.

### 9. `IOptionsMonitor<T>` snapshot и `static`-лямбды в Minimal API
- `ProductImageStorageOptions` внедряется через `IOptionsMonitor<T>` (Singleton с поддержкой hot-reload и `ValidateDataAnnotations().ValidateOnStart()`). Внутри обработчиков текущее значение считывается в локальную переменную `var options = storageOptionsMonitor.CurrentValue;` **один раз на запрос**, чтобы исключить чтение несогласованной смеси старого и нового конфига при обновлении в середине цикла.
- В эндпоинтах Minimal API обработчики подключаются через `static`-лямбды (компилятор ошибкой `CS8820` запрещает случайный захват переменных в замыкание `DisplayClass`).

---

## Антипаттерны, которые мы разобрали и осознанно НЕ взяли

| Антипаттерн | Почему опасен на практике и под нагрузкой | Что применено вместо него |
|---|---|---|
| **Открытая DB-транзакция поверх HTTP к `Identity` или загрузки в S3** | Держит соединение в `idle in transaction` сотни миллисекунд, исчерпывает пул коннектов БД, блокирует строки и выталкивает `Scoped`-объекты в Gen 1/2. | Чтение владельца в отдельной короткой транзакции → закрытие `await using` → HTTP/S3 без транзакции → короткая write-транзакция с `forUpdate: true`. |
| **Синхронный HTTP fan-out (`Catalog → Identity + Inventory + Order`) на чтении каталога** | Суммирует латентность всех сервисов, роняет витрину при падении любого смежного сервиса и множит сетевой трафик на размер страницы. | Выделенная кросс-сервисная **PostgreSQL Read-Model БД** (`catalog_product_cards`) с асинхронными проекциями и 0 HTTP-вызовов на публичном чтении. |
| **Один глобальный номер версии на всю строку Read-Model** | Более свежая версия события из `Inventory` может заблокировать или затереть обновление из `Catalog` или `Order`. | **4 независимых watermark-столбца** (`CatalogSearchRevision`, `OwnerProjectionVersion`, `InventoryProjectionVersion`, `OrderProjectionVersion`). |
| **`byte[]` для изображений до 5 МБ** | Каждый объект ≥ 85 КБ улетает в LOH, фрагментирует кучу и провоцирует паузы Gen 2 GC. | Потоковая передача через `Stream` + `ContentLengthBytes` до адаптера S3/MinIO (`IProductImageStorage`). |
| **`MediatR` (`ISender.Send`) ради пайплайнов** | Скрывает реальные зависимости эндпоинтов, добавляет поиск по `ConcurrentDictionary` и цепочки аллоцируемых делегатов `RequestHandlerDelegate` на каждый вызов. | Явные `ICommandHandler` / `IQueryHandler` в `Kernel.Platform.Cqrs` + 3-слойный `Scrutor.Decorate` один раз при старте. |
| **Наивный `FluentValidation`: дублирование правил VO, `Transient`/`Scoped`-валидаторы или `MustAsync` в БД** | Хардкод `.MinimumLength(3)` разъезжается с `ProductName`; `Transient` перекомпилирует Expression Trees на каждом запросе; `MustAsync` в БД провоцирует гонки TOCTOU и N+1. | `FluentValidation` 12.1.1 + `MustBeValueObject(...)` (делегирование фабрикам Domain VO без дублирования), регистрация строго как **`Singleton`** через Scrutor, передача `DomainError` через `CustomState` (0 сериализации) и синхронный `Validate`. |
| **`ValueTask<T>` на всех CQRS-обработчиках** | Усложняет state machine, ломает `Task.WhenAll` и провоцирует трудноотлавливаемые баги при двойном `await`, не давая выигрыша на асинхронном SQL/HTTP I/O. | `Task<T>` для всех хэндлеров и БД-портов; точечный `ValueTask<string>` только на синхронном CPU-методе `IProductImageUrlBuilder.BuildPresignedUrlAsync`. |
| **`CancellationToken cancellationToken = default` в `Handle`** | Разработчик забывает передать `HttpContext.RequestAborted` — отменённый клиентский запрос продолжает грузить БД и сеть. | Обязательный `CancellationToken cancellationToken` без `= default` во всех `ICommandHandler.Handle` и `IQueryHandler.Handle`. |
| **N+1 чтение картинок в цикле по странице** | 50 отдельных запросов `GetProductImageAsync` на страницу из 50 товаров. | Батчевый `ProductImageUrlAttacher` с 1 вызовом `IProductImageReader.GetProductImagesByIdsAsync` на страницу. |
| **Зависимость `SearchProductsQueryHandler` от толстого `IProductRepository`** | Нарушает ISP: read-сценарий поиска получает доступ к методам мутации агрегата и тащит лишние моки в тестах. | Узкие интерфейсы чтения без суффикса `Port`: `IProductSearchReader` + `IProductImageReader`. |
| **`logger.LogInformation("... {Elapsed}", ms)` и высококардинальные теги метрик (`product_id`)** | Боксинг значимых типов в `object[]`, форматирование при выключенном логе и OOM в Prometheus от миллионов уникальных `product_id`. | `[LoggerMessage]` Source Generator + `Stopwatch.GetTimestamp()` + `Meter`/`TagList` строго с низкокардинальными тегами (`handler`, `kind`, `outcome`, `error_type`). |
| **`double` для цен и `LINQ` + `string.Replace` в парсере курсоров** | Двоичный дрейф цен (`0.1 + 0.2`) и 8+ промежуточных аллокаций в Gen 0 на каждый курсор. | `decimal` во всех командах/запросах/курсорах + `ReadOnlySpan<char>`, SIMD `SearchValues<char>`, `stackalloc`, `Utf8JsonReader`/`Utf8JsonWriter`. |
