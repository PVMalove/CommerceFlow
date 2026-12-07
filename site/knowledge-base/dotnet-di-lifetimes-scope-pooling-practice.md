# Жизненные циклы DI в .NET 10: Singleton, Scoped, Transient, Pooling и ScopeFactory на коде CommerceFlow

Практический конспект уровня **Middle и Senior** по проектированию графа зависимостей в `Microsoft.Extensions.DependencyInjection`. Разбираем `Singleton`, `Scoped`, `Transient`, `AddDbContextFactory`, `AddPooledDbContextFactory` (пулируемая фабрика DbContext, которая переиспользует инстансы контекста на highload и экономит аллокации Gen0), `IServiceScopeFactory.CreateAsyncScope()`, `IHttpClientFactory` (транспортный пул сокетов для `HttpClient`, управляющий `PooledConnectionLifetime` против `TIME_WAIT` и устаревшего DNS) и `Scrutor`-декораторы. Все решения показаны на реальном коде CommerceFlow (ProductsFlow) с объяснением, почему каждый сервис получил именно этот lifetime.

## 1. Как DI-контейнер управляет памятью и временем жизни объектов

Встроенный контейнер .NET хранит экземпляры в двух областях: **Root Scope** (живёт до остановки `IHost`) и **Child Scope** (создаётся на каждый HTTP- или gRPC-запрос, либо вручную через `IServiceScopeFactory.CreateAsyncScope()`).

| Lifetime | Когда создаётся | Где хранится ссылка | Когда вызывается `Dispose` / `DisposeAsync` | Главное правило выбора |
| --- | --- | --- | --- | --- |
| `Singleton` | 1 раз за жизнь процесса | `RootScope.ResolvedServices` | При остановке хоста (`SIGTERM`) | Дорогие потокобезопасные ресурсы: пулы, компилируемые схемы, метрики, кэши и фабрики. |
| `Scoped` | 1 раз на HTTP/gRPC-запрос или ручной `AsyncScope` | `ChildScope.ResolvedServices` | При завершении запроса или выходе из `await using var scope` | Непотокобезопасные объекты, которые разделяют состояние или транзакцию внутри одной операции (`DbContext`, репозитории, `TransactionContext`). |
| `Transient` | На каждый `GetService` или параметр конструктора | Не кэшируется, но при реализации `IDisposable` ссылка кладётся в `_disposables` текущего scope | При закрытии текущего scope | Лёгкие stateless-обработчики и обёртки без тяжёлой инициализации и без `IDisposable` в Root Scope. |

Скрытая утечка `Transient + IDisposable` возникает, когда `Transient`-сервис реализует `IDisposable` (контракт синхронного освобождения ресурсов для `using`, в пару к `IAsyncDisposable` для `await using`) и резолвится из Root Scope или внутри `Singleton`. Контейнер обязан сложить каждый созданный объект в список `_disposables` корневого провайдера, поэтому экземпляры оседают в Gen2 до перезапуска пода.

Captive Dependency (захваченная зависимость) случается, когда `Singleton` принимает в конструктор `Scoped`-зависимость вроде `DbContext`. Контекст перестаёт освобождаться после запроса, копит Change Tracker до OOM и падает на параллельных запросах с `InvalidOperationException: A second operation was started on this context`.

> **Главная ошибка:** внедрить `Scoped`-сервис (`DbContext`) или `Transient` Typed `HttpClient` напрямую в `Singleton` или `BackgroundService`. В первом случае сервис ловит Captive Dependency и падает под параллельной нагрузкой, а во втором навсегда замораживает первый `HttpMessageHandler` и перестаёт обновлять DNS в Kubernetes. Передавайте в синглтон `IServiceScopeFactory`, `IDbContextFactory<T>` или `IHttpClientFactory`.

## 2. Матрица реальных регистраций в CommerceFlow: ЧТО, КАК и ПОЧЕМУ

| Сервис в CommerceFlow | Lifetime / способ регистрации | Файл в `backend/` | Почему именно так |
| --- | --- | --- | --- |
| `NpgsqlDataSource` | `Singleton` | `Order.Infrastructure/Inject.cs` | Держит физический пул TCP-соединений и кэш подготовленных SQL-планов. Создание на запрос убьёт пулинг и сокеты. |
| `OrderDbContext` | `AddDbContextFactory` + `Scoped` | `Order.Infrastructure/Inject.cs` | `DbContext` не потокобезопасен и держит одну SQL-транзакцию. Поверх общего Singleton `NpgsqlDataSource` создаётся изолированный контекст на операцию. |
| `CatalogDbContext` | `AddPooledDbContextFactory` + `Scoped` фасад | `Catalog.Infrastructure/Inject.cs` | На highload витрины сбрасывает и переиспользует инстансы `DbContext` из пула, снижая давление на GC Gen0. |
| `OrderSagaDbContext` | Отдельный `Scoped` `AddDbContext` | `Order.Sagas/Inject.cs` | Физический Bulkhead (`order-saga-db`): свой пул соединений, отдельная схема `order_saga` и MassTransit Outbox не мешают клиентскому `OrderDbContext`. |
| `ICartRepository`, `IOrderRepository`, `OrderTransactionContext` | `Scoped` (`TryAddScoped`) | `Order.Infrastructure/Inject.cs` | Все репозитории внутри одной транзакции обязаны получить один и тот же экземпляр `OrderDbContext` и общий `TraceContext`. |
| `IOrderReadStore` (`PostgresOrderReadStore`) | `Singleton` (`TryAddSingleton`) | `Order.Infrastructure/Inject.cs` | Stateless-обёртка над read-replica `NpgsqlDataSource`: открывает короткий контекст через `await using` внутри метода и не хранит состояние между вызовами. |
| `PostgresCheckoutUnitOfWorkFactory` / `PostgresCatalogUnitOfWorkFactory` | `Singleton` (инжектит `IServiceScopeFactory`) | `Order.Infrastructure/Inject.cs`, `Catalog.Infrastructure/Inject.cs` | Сама фабрика не держит `DbContext`. Вместо этого на каждый `BeginAsync()` она открывает изолированный `AsyncScope` через фабрику скоупов. |
| `IValidator<T>` (FluentValidation) | `Singleton` (`WithSingletonLifetime`) | `Order.Application/Inject.cs` | Валидаторы stateless. Регистрация как `Singleton` компилирует Expression Trees правил один раз за жизнь процесса. |
| `ICommandHandler<,>` + Scrutor Decorators | `Transient` (`AddTransient` + `Decorate`) | `Order.Application/Inject.cs` | Обработчики (`CheckoutCommandHandler`) не держат `DbContext` напрямую, а принимают Singleton-фабрики (`ICheckoutUnitOfWorkFactory`, `OrderAuthorizer`, метрики). Scrutor оборачивает их цепочкой Logging, Metrics, Validation и Handler. |
| `OrderSagaTimeoutWorker` (`BackgroundService`) | `Singleton` (`AddHostedService`) + `IServiceScopeFactory` | `Order.Sagas/Inject.cs`, `OrderSagaTimeoutWorker.cs` | Фоновый воркер живёт весь процесс. На каждый тик `PeriodicTimer` он открывает `await using var scope` через `CreateAsyncScope()` и резолвит Scoped `OrderSagaTimeoutDispatcher`. |
| `BffSessionCipher` / `BffOriginCsrfValidator` | `Singleton` + `IOptionsMonitor<T>` | `Storefront.Infrastructure` / `Storefront.Host.Api` | Оба сервиса потокобезопасны и не имеют per-request состояния, но должны подхватывать ротацию ключей шифрования и `AllowedWebOrigins` без рестарта. Поэтому выбран `IOptionsMonitor` (Singleton), а не `IOptionsSnapshot` (Scoped). |
| `AddOrderCatalogClient` (`HttpClient`) | `Transient` Typed client + пулируемый `HttpMessageHandler` | `Order.CatalogClient/Inject.cs` | `IHttpClientFactory` переиспользует `SocketsHttpHandler` и ротирует его по `HandlerLifetime` для обновления DNS, защищая от `TIME_WAIT` Socket Exhaustion. |

## 3. Реальный код DI в CommerceFlow с пояснением каждой регистрации

### 3.1. Infrastructure-слой `Order`: Singleton `NpgsqlDataSource`, Scoped-репозитории и Factory

```csharp
// Реальный код: backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Inject.cs
public static IServiceCollection AddOrderInfrastructure(this IServiceCollection services, string connectionString)
{
    // Singleton: NpgsqlDataSource владеет физическим пулом TCP-соединений и кэшем подготовленных запросов.
    services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
    services.AddOrderPostgresRepositories();

    // Transient: лёгкий одноразовый публикатор без разделяемого состояния между вызовами.
    services.AddTransient<PostgresSagaOutboxPublisher>();
    return services;
}

public static IServiceCollection AddOrderPostgresRepositories(this IServiceCollection services)
{
    // AddDbContextFactory поверх Singleton NpgsqlDataSource даёт и фабрику для явных транзакций,
    // и Scoped OrderDbContext поверх одного общего пула подключений.
    services.AddDbContextFactory<OrderDbContext>((provider, options) =>
        options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>()));

    // Scoped: все репозитории и OrderTransactionContext внутри одного scope
    // разделяют один экземпляр OrderDbContext и одну активную NpgsqlTransaction.
    services.TryAddScoped(_ => new OrderTransactionContext());
    services.TryAddScoped<ICartRepository, PostgresCartRepository>();
    services.TryAddScoped<IOrderRepository>(provider => new PostgresOrderRepository(
        provider.GetRequiredService<OrderDbContext>(),
        provider.GetRequiredService<OrderTransactionContext>().TraceContext));
    services.TryAddScoped<IIdempotencyKeyRepository, PostgresIdempotencyKeyRepository>();
    services.TryAddScoped<ISagaCommandOutboxRepository, PostgresSagaCommandOutboxRepository>();

    // Singleton для ReadStore и UnitOfWorkFactory: они stateless и не захватывают Scoped OrderDbContext.
    // Фабрика открывает свежий AsyncScope внутри BeginAsync().
    services.TryAddSingleton<IOrderReadStore>(provider =>
        new PostgresOrderReadStore(provider.GetRequiredService<NpgsqlDataSource>()));
    services.TryAddSingleton<PostgresCheckoutUnitOfWorkFactory>();
    services.TryAddSingleton<ICheckoutUnitOfWorkFactory>(provider =>
        provider.GetRequiredService<PostgresCheckoutUnitOfWorkFactory>());
    // TimeProvider.System не хранит состояния и позволяет легко подменять часы в тестах.
    services.TryAddSingleton(TimeProvider.System);
    return services;
}
```

### 3.2. Highload-пулирование `DbContext` в `Catalog`: связка из двух строк и `PostgresProductImageReader` как `Singleton`

```csharp
// Реальный код: backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Infrastructure/Inject.cs

// 1. Создаём единый пул контекстов и регистрируем Singleton-фабрику IDbContextFactory<CatalogDbContext>.
//    UseQueryLocks вынесен сюда, чтобы сам класс CatalogDbContext оставался строго stateless.
services.AddPooledDbContextFactory<CatalogDbContext>(options =>
    options.UseNpgsql(connectionString).UseQueryLocks());

// 2. Добавляем Scoped-фасад поверх того же пула: если Scoped-репозиторий, Outbox или Migrator
//    запрашивают CatalogDbContext напрямую, контейнер выдаёт им экземпляр из той же фабрики.
services.AddScoped(provider =>
    provider.GetRequiredService<IDbContextFactory<CatalogDbContext>>().CreateDbContext());

// Stateless read-only читатель поверх IDbContextFactory: безопасно работает как Singleton.
services.AddSingleton<IProductImageReader, PostgresProductImageReader>();

// Stateless кодеки и системные часы регистрируем как Singleton (ноль аллокаций на запрос).
services.TryAddSingleton(TimeProvider.System);
services.TryAddSingleton<ICatalogCursorCodec, CatalogCursorCodec>();
services.TryAddSingleton(static _ => new ProductEventCodec());
```

Почему здесь нужны обе строки (`AddPooledDbContextFactory` и `AddScoped` через фабрику), а не какая-то одна:

1. В одном сервисе живут два типа потребителей БД. `Scoped`-сервисам с общим Unit of Work (`PostgresProductRepository`, `PostgresEventStore<CatalogDbContext>`, `PostgresTransactionalEventOutbox<CatalogDbContext>`, `Host.Migrator`) нужен один и тот же `CatalogDbContext` на всю операцию, чтобы сохранять товар, события и Outbox в одной транзакции. `Singleton`-сервисам и независимым читателям (`PostgresProductImageReader`) нельзя отдавать `Scoped CatalogDbContext` из-за Captive Dependency, поэтому они берут `IDbContextFactory<CatalogDbContext>` и открывают короткоживущий контекст на один вызов.
2. `AddPooledDbContextFactory<T>` сам по себе не регистрирует `CatalogDbContext`. Если оставить только первую строку, любой сервис с `CatalogDbContext` в конструкторе упадёт при старте с `Unable to resolve service for type 'CatalogDbContext'`. Если же рядом добавить обычный `AddDbContext`, настройки придётся дублировать, а `Scoped`-контексты начнут создаваться мимо пула с лишними аллокациями в Gen0.
3. Вторая строка объединяет оба сценария на одном пуле. Первый `Scoped`-сервис запрашивает `CatalogDbContext`, DI вызывает фабрику один раз на этот scope и достаёт готовый экземпляр из пула. Остальные `Scoped`-сервисы в этом запросе получают тот же экземпляр, сохраняя единый Unit of Work. Когда HTTP-запрос или `CreateAsyncScope()` завершается, DI вызывает `DisposeAsync()`, контекст сбрасывает `ChangeTracker` (`ResetState`) и возвращается в пул вместо GC.
4. `CatalogDbContext` при этом остаётся stateless. В полях контекста нет данных запроса (`ActorUserId`, `TenantId`): всё состояние операции вынесено в отдельный `Scoped`-сервис `CatalogOperationContext`, поэтому данные одного пользователя не утекут к другому.

Как выбирать lifetime ради производительности на примере `PostgresProductImageReader` (`Singleton`):

```csharp
// Реальный код: backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Infrastructure/Repositories/PostgresProductImageReader.cs
public sealed class PostgresProductImageReader(IDbContextFactory<CatalogDbContext> contextFactory)
    : IProductImageReader
{
    public async Task<ProductImage?> GetProductImageAsync(ProductId productId, CancellationToken ct = default)
    {
        // Берём локальный контекст из пула ровно на один быстрый SELECT (2-3 мс) и сразу возвращаем обратно.
        await using var context = await contextFactory.CreateDbContextAsync(ct);
        // Скомпилированный запрос EF.CompileAsyncQuery убирает затраты на трансляцию LINQ-дерева.
        var row = await GetByIdCompiled(context, productId.Value, ct);
        return row is null ? null : ToImage(row);
    }
}
```

`PostgresProductImageReader` не хранит внутри себя `CatalogDbContext`. Он принимает потокобезопасную `Singleton`-фабрику `IDbContextFactory<CatalogDbContext>` и на каждый вызов берёт свой локальный контекст через `await using`:

1. Объект полностью stateless и не создаёт лишних аллокаций на горячем пути. `IProductImageReader` вызывается в публичном поиске витрины (`SearchProductsQueryHandler.cs`), и пересоздавать его как `Scoped` или `Transient` на тысячах RPS бессмысленно.
2. Нет Captive Dependency. Читатель безопасно передаётся в `BackgroundService`, другой `Singleton` (например, координатор кэша) или `Transient` query-handler, а также работает внутри параллельного `Task.WhenAll(...)`: каждый поток получает собственный `CatalogDbContext` из пула.
3. Контекст не висит до конца всего HTTP-запроса. При `Scoped DbContext` экземпляр жил бы до завершения ответа, пока обработчик ходит в OpenSearch и формирует S3 presigned URLs. Через фабрику он живёт 2-3 мс на один запрос `AsNoTracking()` с `EF.CompileAsyncQuery` и сразу уходит назад в пул.
4. Чистое чтение изолировано от write-транзакции. `Scoped` нужен тем, кто делит одну транзакцию и `ChangeTracker` (`PostgresProductRepository` и `PostgresTransactionalEventOutbox`), а read-only читателю общий `UnitOfWork` не требуется.

> **Две короткие формулы для интервью:**
> 1. *«Связка `AddPooledDbContextFactory` и `AddScoped` поверх той же фабрики является официальным паттерном EF Core, когда в одном сервисе нужны и `Singleton`-потребители через фабрику, и обычные `Scoped`-репозитории с общим Unit of Work из одного пула без дублирования настроек».*
> 2. *«`DbContext` никогда не бывает `Singleton`. А вот stateless-читатель поверх `IDbContextFactory<T>` правильно регистрировать как `Singleton`, потому что сам объект не хранит состояния, а каждый вызов метода получает изолированный контекст из пула».*

### 3.3. Application-слой `Order`: Singleton-валидаторы, Transient CQRS-обработчики и `Scrutor`

```csharp
// Реальный код: backend/services/Order/src/Core/ProductsFlow.Order.Application/Inject.cs

// Singleton для FluentValidation: Expression Trees правил валидации компилируются один раз на старте.
services.Scan(scan => scan
    .FromAssemblies(typeof(Inject).Assembly)
    .AddClasses(classes => classes.AssignableTo(typeof(IValidator<>)), publicOnly: false)
    .AsImplementedInterfaces()
    .WithSingletonLifetime());

// Transient + Scrutor Decorators (цепочка Logging -> Metrics -> Validation -> Handler):
// обработчики stateless (получают Singleton ICheckoutUnitOfWorkFactory),
// а Scrutor собирает конвейер без MediatR и без reflection-диспетчеризации в рантайме.
services.AddTransient<ICommandHandler<CheckoutCommand, OrderView>, CheckoutCommandHandler>();
services.Decorate<ICommandHandler<CheckoutCommand, OrderView>, ValidationCommandHandlerDecorator<CheckoutCommand, OrderView>>();
services.Decorate<ICommandHandler<CheckoutCommand, OrderView>, MetricsCommandHandlerDecorator<CheckoutCommand, OrderView>>();
services.Decorate<ICommandHandler<CheckoutCommand, OrderView>, LoggingCommandHandlerDecorator<CheckoutCommand, OrderView>>();
```

### 3.4. Безопасный мост из `Singleton` в `Scoped` в воркерах и UnitOfWork-фабриках

```csharp
// Реальный код: backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Timeouts/OrderSagaTimeoutWorker.cs
public sealed class OrderSagaTimeoutWorker(
    // Принимаем IServiceScopeFactory вместо OrderSagaTimeoutDispatcher напрямую:
    // BackgroundService живёт как Singleton, а Dispatcher зависит от Scoped OrderSagaDbContext.
    IServiceScopeFactory scopes,
    OrderSagaOptions options,
    ILogger<OrderSagaTimeoutWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.TimeoutPollInterval);
        do
        {
            try
            {
                // Вызываем CreateAsyncScope (а не CreateScope), потому что DbContext и NpgsqlTransaction
                // реализуют IAsyncDisposable: асинхронное закрытие не блокирует поток ThreadPool
                // и не падает на чисто асинхронных сервисах.
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<OrderSagaTimeoutDispatcher>()
                    .RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogError(ex, "Failed to dispatch persisted order saga timeouts."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
```

В `PostgresCheckoutUnitOfWorkFactory.cs` и `PostgresCatalogUnitOfWorkFactory.cs` добавлена страховка от утечки scope, если ошибка случилась до возврата UnitOfWork:

```csharp
// Реальный код: backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Transactions/PostgresCheckoutUnitOfWorkFactory.cs
var scope = scopeFactory.CreateAsyncScope();
try
{
    var services = scope.ServiceProvider;
    // Передаём контекст трассировки в Scoped-контейнер до резолва репозиториев.
    services.GetRequiredService<OrderTransactionContext>().TraceContext = traceContext;
    var context = services.GetRequiredService<OrderDbContext>();
    var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
    // Передаём владение scope внутрь UnitOfWork: он закроет его при собственном DisposeAsync.
    return new PostgresCheckoutUnitOfWork(scope, transaction, ...);
}
catch
{
    // Если BeginTransactionAsync упал, вызывающий код ещё не получил UnitOfWork,
    // поэтому фабрика освобождает scope сама, чтобы не допустить утечки ресурсов.
    await scope.DisposeAsync();
    throw;
}
```

## 4. Четыре опасные ловушки DI и защита от них в CommerceFlow

1. **Captive Dependency внутри ручной лямбда-фабрики.**
   Флаг `ValidateOnBuild = true` статически проверяет конструкторы, но не видит вызов `GetRequiredService` для `OrderDbContext` внутри ручной фабрики `AddSingleton`. Защита простая: включайте оба флага (`ValidateScopes = true` и `ValidateOnBuild = true`) и прогоняйте DI-тесты, которые резолвят реальные графы всех хостов (`CatalogStep5HostsTests.cs`, `OrderDependencyInjectionIntegrationTests.cs`).
2. **Typed `HttpClient` внутри `Singleton`.**
   Регистрация типизированного клиента через `AddHttpClient` делает `HttpCatalogClient` сервисом с lifetime **`Transient`**. Если внедрить его в `Singleton`, он навсегда заморозит первый `HttpMessageHandler` и сломает обновление DNS по `HandlerLifetime` (2 минуты). Внутри `Singleton` инжектите `IHttpClientFactory` и вызывайте `CreateClient("catalog")` либо делайте сам клиент не-синглтонным.
3. **Разница между `IOptions<T>`, `IOptionsSnapshot<T>` и `IOptionsMonitor<T>`.**
   - `IOptions<T>` имеет lifetime **Singleton** и читает конфиг один раз на старте без hot-reload.
   - `IOptionsSnapshot<T>` (Scoped-снимок конфигурации, который перечитывается для нового запроса и остаётся неизменным в ходе текущего запроса) имеет lifetime **Scoped**, поэтому его нельзя внедрять в `Singleton`.
   - `IOptionsMonitor<T>` (Singleton-наблюдатель за настройками с живым отслеживанием изменений через `CurrentValue` и `OnChange`) работает в `Singleton`. Именно его используют `BffSessionCipher` (шифратор сессий BFF с обратимым шифрованием AES-256-GCM) и `BffOriginCsrfValidator` (валидатор Origin и CSRF-токена без изменения состояния) для ротации ключей без рестарта подов.
4. **Отключённая проверка DI в Production по умолчанию.**
   В ASP.NET Core флаги `ValidateScopes` (проверка границ DI-скоупов, которая сразу бросает исключение при получении Scoped-сервиса из Singleton или root-провайдера) и `ValidateOnBuild` (проверка зависимостей при сборке контейнера по принципу fail-fast на старте) включены по умолчанию только в `Development`. В CommerceFlow сборку DI-графов всех 20+ хостов (API, OutboxWorker, SagaWorker, ReadModelWorker, SearchWorker, Migrator) проверяют автотесты на каждом `dotnet test`.

## 5. Как это проверяется в автотестах (пример матрицы)

| Тестовый класс | Что проверяет | Зачем нужен на CI |
| --- | --- | --- |
| `OrderDependencyInjectionIntegrationTests.cs` | Полная сборка DI-контейнера `Order` с `ValidateScopes = true` и `ValidateOnBuild = true` | Ловит Captive Dependency и забытые регистрации до деплоя |
| `CatalogStep5HostsTests.cs` | Сборка DI всех **6 хостов** `Catalog` (API, Migrator, Outbox/Owner/ReadModel/Search Workers) | Гарантирует, что read-воркеры не тянут Write `DbContext`, а все зависимости резолвятся |
| `OrderApplicationDependencyInjectionTests.cs` | Регистрация всех `IValidator<T>` как `Singleton` и порядок трёх декораторов Scrutor | Не даёт случайно перепутать порядок Logging, Metrics, Validation и Handler |

## 6. Код в проекте ProductsFlow

- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Inject.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Inject.cs): регистрация Singleton `NpgsqlDataSource`, `AddDbContextFactory<OrderDbContext>`, Scoped-репозиториев и Singleton `ICheckoutUnitOfWorkFactory`.
- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Infrastructure/Inject.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Infrastructure/Inject.cs): `AddPooledDbContextFactory<CatalogDbContext>` и Scoped-фасад поверх пула.
- [`backend/services/Order/src/Core/ProductsFlow.Order.Application/Inject.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Core/ProductsFlow.Order.Application/Inject.cs): Singleton `IValidator<T>`, Transient `ICommandHandler<,>` и 3-слойные декораторы Scrutor.
- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Inject.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Inject.cs): изолированный `OrderSagaDbContext`, MassTransit Outbox и `AddHostedService<OrderSagaTimeoutWorker>()`.
- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Timeouts/OrderSagaTimeoutWorker.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Timeouts/OrderSagaTimeoutWorker.cs): паттерн `BackgroundService` с `IServiceScopeFactory.CreateAsyncScope()`.
- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Transactions/PostgresCheckoutUnitOfWorkFactory.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Transactions/PostgresCheckoutUnitOfWorkFactory.cs): фабрика изолированных транзакций с освобождением scope через `DisposeAsync()` в блоке `catch`.
- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Infrastructure/Transactions/PostgresCatalogUnitOfWorkFactory.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Infrastructure/Transactions/PostgresCatalogUnitOfWorkFactory.cs): создание scope с общим пулируемым `CatalogDbContext` и `CatalogOperationContext`.
- [`backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OrderDependencyInjectionIntegrationTests.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OrderDependencyInjectionIntegrationTests.cs): CI-проверка DI-графа `Order`.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. Как я выбираю время жизни сервиса в DI (~1 мин).**
> «Я выбираю lifetime по двум вопросам: есть ли у объекта изменяемое состояние на операцию и сколько стоит его создание. Всё тяжёлое и потокобезопасное регистрирую строго как `Singleton`. Сюда входят `NpgsqlDataSource` (корневой Singleton-пул подключений PostgreSQL, который владеет TCP-сокетами и кэшем подготовленных запросов), `IConnectionMultiplexer`, счётчики метрик OpenTelemetry, скомпилированные валидаторы `FluentValidation`, `TimeProvider` (абстракция времени в .NET 8+, позволяющая подменять реальные часы на `FakeTimeProvider` в юнит-тестах без `Thread.Sleep`) и кодеки. Всё, что разделяет транзакцию, `ChangeTracker` или контекст трассировки внутри одной операции (`DbContext`, репозитории, `OrderTransactionContext`), регистрирую как `Scoped`. `Transient` оставляю для лёгких stateless-обработчиков и обёрток. При этом обязательно проверяю, не реализуют ли они `IDisposable`, чтобы не словить утечку в `_disposables` корневого скоупа».
>
> **2. Как это реально собрано в `Order` и `Catalog` (CommerceFlow) (~1.5 мин).**
> «В `Order.Infrastructure/Inject.cs` мы регистрируем один `Singleton` `NpgsqlDataSource` на пул соединений, а поверх него подключаем `AddDbContextFactory<OrderDbContext>` и `Scoped`-репозитории (`ICartRepository`, `IOrderRepository`, `IIdempotencyKeyRepository`). Внутри одного Unit of Work они получают общий `OrderDbContext` и одну транзакцию. В `Catalog.Infrastructure/Inject.cs` под высокий RPS мы пошли дальше и взяли `AddPooledDbContextFactory<CatalogDbContext>`, чтобы переиспользовать инстансы контекста. В `Order.Application/Inject.cs` валидаторы `IValidator<T>` зарегистрированы как `Singleton` (Expression Trees компилируются один раз), а CQRS-обработчики работают как `Transient` поверх `Singleton`-фабрики `ICheckoutUnitOfWorkFactory`. Сверху `Scrutor` оборачивает их в цепочку Logging, Metrics, Validation и Handler».
>
> **3. Мост из `Singleton` в `Scoped`: воркеры и фабрики (~1 мин).**
> «Самая частая ошибка в бэкенде это Captive Dependency, когда `BackgroundService` (он всегда `Singleton`) принимает в конструктор `DbContext` или другой `Scoped`-сервис. В `OrderSagaTimeoutWorker` (фоновый Singleton-воркер таймаутов саги, который на каждый тик запускает Scoped-диспетчер) и в `PostgresCheckoutUnitOfWorkFactory` (Singleton-фабрика Unit of Work для PostgreSQL, открывающая новый `AsyncScope` на каждую транзакцию) мы вместо этого инжектим `IServiceScopeFactory`. На каждый тик или транзакцию код открывает `await using var scope` через `CreateAsyncScope()` (метод возвращает `AsyncServiceScope` для асинхронного освобождения). Это важно, потому что `DbContext` и `NpgsqlTransaction` реализуют `IAsyncDisposable`, а синхронный `CreateScope().Dispose()` устроит sync-over-async или упадёт на чисто асинхронном ресурсе».
>
> **4. `HttpClient`, `IOptionsMonitor` и физическая изоляция контекстов (~1 мин).**
> «На Senior-интервью часто спрашивают про две тонкости. Первая касается Typed `HttpClient` из `AddHttpClient`: он имеет lifetime `Transient`, поэтому его нельзя внедрять в `Singleton`, иначе он заморозит первый `SocketsHttpHandler` и перестанет обновлять DNS. Вторая касается настроек: для живой ротации ключей шифрования сессий в `BffSessionCipher` (Singleton) мы берём `IOptionsMonitor<T>`, а не `IOptionsSnapshot<T>` (он Scoped). Дополнительно в `Order` мы разнесли `OrderDbContext` и `OrderSagaDbContext` по разным БД, чтобы поллинг саги физически не конкурировал с API».
>
> **5. Механическая защита DI на CI (~0.5 мин).**
> «В ASP.NET Core флаги `ValidateScopes` и `ValidateOnBuild` по умолчанию работают только в Development. Поэтому мы проверяем сборку полных DI-графов всех хостов автотестами (`OrderDependencyInjectionIntegrationTests`, `CatalogStep5HostsTests`) на каждом коммите. Это ловит Captive Dependency и пропущенные регистрации за секунды на CI, а не ночью в продакшене».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `Transient + IDisposable` | «Что произойдёт, если `Singleton` 1000 раз вызовет `GetRequiredService` для `MyTransientDisposable`?» | Root Scope сложит все 1000 экземпляров во внутренний `_disposables` и не отпустит их до остановки приложения. Это классическая утечка памяти. Нужно создавать `CreateAsyncScope()` или выносить владение ресурсом наружу. |
| `ValidateOnBuild` | «Какой баг DI проскочит мимо `ValidateOnBuild = true`?» | Захват `Scoped`-сервиса внутри ручной лямбда-фабрики `AddSingleton`, открытые дженерики и неиспользуемые фабрики. Поэтому нужны `ValidateScopes = true` и интеграционный smoke-тест резолва. |
| `CreateAsyncScope` | «Что будет при вызове синхронного `CreateScope()` в блоке `using`, если внутри есть сервис только с `IAsyncDisposable`?» | Контейнер выбросит `InvalidOperationException: Type '...' only implements IAsyncDisposable. Use DisposeAsync to dispose the container`. |
| `AddPooledDbContextFactory` | «Можно ли передать Scoped-сервис (например `ICurrentUser`) в конструктор пулируемого `DbContext`?» | Нет. Пулируемый `DbContext` живёт дольше одного scope и сбрасывается между запросами. Дополнительные per-request поля вроде `RequestTenantId` нужно выставлять и очищать явно, как в `PostgresCatalogUnitOfWorkFactory`. |
| `Scrutor` vs `MediatR` | «Зачем декорировать `ICommandHandler<,>` через `Scrutor` вместо `MediatR`?» | Получаем типобезопасный прямой вызов конкретного обработчика без скрытой маршрутизации и reflection-посредника, явный порядок декораторов в коде (Logging, Metrics, Validation, Handler) и нулевые лицензионные или рантайм-накладные расходы. |
