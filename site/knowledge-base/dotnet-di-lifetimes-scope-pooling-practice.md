# Жизненные циклы DI в .NET 10: Singleton, Scoped, Transient, Pooling и ScopeFactory на коде CommerceFlow

Практический конспект уровня **Middle → Senior** по проектированию графа зависимостей в `Microsoft.Extensions.DependencyInjection`: как устроены `Singleton`, `Scoped`, `Transient`, `AddDbContextFactory` (пулируемая фабрика DbContext — Pooled переиспользует инстансы контекста на highload, экономя аллокации Gen0), `AddPooledDbContextFactory`, `IServiceScopeFactory.CreateAsyncScope()`, `IHttpClientFactory` (транспортный пул сокетов для HttpClient — управляет PooledConnectionLifetime, предотвращая TIME_WAIT и устаревший DNS) и `Scrutor`-декораторы — **с реальными фрагментами кода из CommerceFlow (ProductsFlow) и объяснением, ПОЧЕМУ каждый сервис зарегистрирован именно с этим временем жизни**.

## 1. Как DI-контейнер управляет памятью и временем жизни объектов

Встроенный контейнер .NET хранит экземпляры в двух областях: **Root Scope** (живёт до остановки `IHost`) и **Child Scope** (создаётся на каждый HTTP/gRPC-запрос или вручную через `IServiceScopeFactory.CreateAsyncScope()`).

| Lifetime | Когда создаётся | Где хранится ссылка | Когда вызывается `Dispose` / `DisposeAsync` | Главное правило выбора |
| --- | --- | --- | --- | --- |
| **`Singleton`** | 1 раз за жизнь процесса | `RootScope.ResolvedServices` | При остановке хоста (`SIGTERM`) | Дорогие потокобезопасные ресурсы (пулы, компилируемые схемы, метрики, кэши, фабрики). |
| **`Scoped`** | 1 раз на HTTP/gRPC-запрос или ручной `AsyncScope` | `ChildScope.ResolvedServices` | При завершении запроса / выходе из `await using var scope` | Непотокобезопасные объекты, разделяющие состояние/транзакцию внутри одной операции (`DbContext`, репозитории, `TransactionContext`). |
| **`Transient`** | На каждый `GetService` / параметр конструктора | **Не кэшируется** (но если реализует `IDisposable`, ссылка кладётся в `_disposables` текущего scope!) | При закрытии текущего scope | Лёгкие stateless-обработчики и обёртки **без** тяжёлой инициализации и без `IDisposable` в Root Scope. |

- **Скрытая утечка `Transient + IDisposable`:** если `Transient`-сервис реализует `IDisposable` (контракт асинхронного освобождения ресурсов — суффикс -able в C# обозначает способность объекта (поддержка await using)) и резолвится из Root Scope (или внутри `Singleton`), контейнер обязан отслеживать его в списке `_disposables` корневого провайдера — каждый созданный экземпляр останется в Gen2 до перезапуска пода!
- **Captive Dependency (захваченная зависимость):** когда `Singleton` принимает в конструктор `Scoped`-зависимость (`DbContext`). В итоге `DbContext` перестаёт освобождаться после запроса, копит Change Tracker до OOM и падает на параллельных запросах с `InvalidOperationException: A second operation was started on this context`.

## 2. Матрица реальных регистраций в CommerceFlow: ЧТО, КАК и ПОЧЕМУ

| Сервис в CommerceFlow | Lifetime / способ регистрации | Файл в `backend/` | Почему именно ТАК |
| --- | --- | --- | --- |
| `NpgsqlDataSource` | **`Singleton`** | `Order.Infrastructure/Inject.cs` | Держит физический пул TCP-соединений и кэш подготовленных SQL-планов. Создание на запрос убьёт пулинг и сокеты. |
| `OrderDbContext` | **`AddDbContextFactory`** + `Scoped` | `Order.Infrastructure/Inject.cs` | `DbContext` не потокобезопасен и держит одну SQL-транзакцию; поверх общего Singleton `NpgsqlDataSource` создаётся изолированный контекст на операцию. |
| `CatalogDbContext` | **`AddPooledDbContextFactory`** + `Scoped` фасад | `Catalog.Infrastructure/Inject.cs` | На highload витрины сбрасывает и переиспользует инстансы `DbContext` из пула, снижая давление на GC Gen0. |
| `OrderSagaDbContext` | Отдельный **`Scoped`** `AddDbContext` | `Order.Sagas/Inject.cs` | Физический Bulkhead (`order-saga-db`): свой пул соединений, отдельная схема `order_saga` и MassTransit Outbox не мешают клиентскому `OrderDbContext`. |
| `ICartRepository`, `IOrderRepository`, `OrderTransactionContext` | **`Scoped`** (`TryAddScoped`) | `Order.Infrastructure/Inject.cs` | Все репозитории внутри одной транзакции обязаны получить **один и тот же** экземпляр `OrderDbContext` и общий `TraceContext`. |
| `IOrderReadStore` (`PostgresOrderReadStore`) | **`Singleton`** (`TryAddSingleton`) | `Order.Infrastructure/Inject.cs` | Stateless-обёртка над read-replica `NpgsqlDataSource`: внутри метода открывает короткий контекст через `await using`, не хранит состояния между вызовами. |
| `PostgresCheckoutUnitOfWorkFactory` / `PostgresCatalogUnitOfWorkFactory` | **`Singleton`** (инжектит `IServiceScopeFactory`) | `Order.Infrastructure/Inject.cs`, `Catalog.Infrastructure/Inject.cs` | Сама фабрика не держит `DbContext` — вместо этого на каждый `BeginAsync()` открывает изолированный `scopeFactory.CreateAsyncScope()`. |
| `IValidator<T>` (FluentValidation) | **`Singleton`** (`WithSingletonLifetime`) | `Order.Application/Inject.cs` | Валидаторы stateless; регистрация как `Singleton` компилирует Expression Trees правил **один раз** за жизнь процесса. |
| `ICommandHandler<,>` + Scrutor Decorators | **`Transient`** (`AddTransient` + `Decorate`) | `Order.Application/Inject.cs` | Обработчики (`CheckoutCommandHandler`) не держат `DbContext` напрямую — они принимают Singleton-фабрики (`ICheckoutUnitOfWorkFactory`, `OrderAuthorizer`, метрики), поэтому лёгкие и stateless; Scrutor оборачивает их цепочкой `Logging → Metrics → Validation → Handler`. |
| `OrderSagaTimeoutWorker` (`BackgroundService`) | **`Singleton`** (`AddHostedService`) + `IServiceScopeFactory` | `Order.Sagas/Inject.cs`, `OrderSagaTimeoutWorker.cs` | Фоновый воркер живёт весь процесс; на каждый тик `PeriodicTimer` открывает `await using var scope = scopes.CreateAsyncScope()` и резолвит `Scoped` `OrderSagaTimeoutDispatcher`. |
| `BffSessionCipher` / `BffOriginCsrfValidator` | **`Singleton`** + `IOptionsMonitor<T>` | `Storefront.Infrastructure` / `Storefront.Host.Api` | Потокобезопасны, нет per-request состояния, но должны подхватывать ротацию ключей шифрования и `AllowedWebOrigins` без рестарта — поэтому `IOptionsMonitor` (Singleton), а не `IOptionsSnapshot` (Scoped). |
| `AddOrderCatalogClient` (`HttpClient`) | **`Transient`** Typed client + пулируемый `HttpMessageHandler` | `Order.CatalogClient/Inject.cs` | `IHttpClientFactory` переиспользует `SocketsHttpHandler` и ротирует его по `HandlerLifetime` (обновление DNS), защищая от `TIME_WAIT` Socket Exhaustion. |

## 3. Реальный код DI в CommerceFlow с пояснением каждой регистрации

### 3.1. Infrastructure-слой `Order`: Singleton `NpgsqlDataSource` + Scoped репозитории + Factory

```csharp
// Реальный код: backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Inject.cs
public static IServiceCollection AddOrderInfrastructure(this IServiceCollection services, string connectionString)
{
    // ПОЧЕМУ Singleton: NpgsqlDataSource управляет пулом TCP-соединений и кэшем типов/подготовленных запросов.
    services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
    services.AddOrderPostgresRepositories();

    // ПОЧЕМУ Transient: лёгкий одноразовый публикатор без разделяемого состояния.
    services.AddTransient<PostgresSagaOutboxPublisher>();
    return services;
}

public static IServiceCollection AddOrderPostgresRepositories(this IServiceCollection services)
{
    // ПОЧЕМУ AddDbContextFactory поверх Singleton NpgsqlDataSource:
    // одновременно даёт и фабрику для явных транзакций, и Scoped OrderDbContext поверх общего пула.
    services.AddDbContextFactory<OrderDbContext>((provider, options) =>
        options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>()));

    // ПОЧЕМУ Scoped: все репозитории и OrderTransactionContext в рамках одного scope
    // разделяют один OrderDbContext и одну активную NpgsqlTransaction!
    services.TryAddScoped(_ => new OrderTransactionContext());
    services.TryAddScoped<ICartRepository, PostgresCartRepository>();
    services.TryAddScoped<IOrderRepository>(provider => new PostgresOrderRepository(
        provider.GetRequiredService<OrderDbContext>(),
        provider.GetRequiredService<OrderTransactionContext>().TraceContext));
    services.TryAddScoped<IIdempotencyKeyRepository, PostgresIdempotencyKeyRepository>();
    services.TryAddScoped<ISagaCommandOutboxRepository, PostgresSagaCommandOutboxRepository>();

    // ПОЧЕМУ Singleton для ReadStore и UnitOfWorkFactory:
    // они stateless и не захватывают Scoped OrderDbContext — фабрика создаёт свежий AsyncScope в BeginAsync().
    services.TryAddSingleton<IOrderReadStore>(provider =>
        new PostgresOrderReadStore(provider.GetRequiredService<NpgsqlDataSource>()));
    services.TryAddSingleton<PostgresCheckoutUnitOfWorkFactory>();
    services.TryAddSingleton<ICheckoutUnitOfWorkFactory>(provider =>
        provider.GetRequiredService<PostgresCheckoutUnitOfWorkFactory>());
    services.TryAddSingleton(TimeProvider.System);
    return services;
}
```

### 3.2. Highload-пулирование `DbContext` в `Catalog`

```csharp
// Реальный код: backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Infrastructure/Inject.cs

// ПОЧЕМУ AddPooledDbContextFactory: на высоком RPS переиспользует инстансы CatalogDbContext
// со сбросом ChangeTracker (UseQueryLocks вынесен сюда, чтобы контекст не зависел от per-instance настроек).
services.AddPooledDbContextFactory<CatalogDbContext>(options =>
    options.UseNpgsql(connectionString).UseQueryLocks());

// Scoped-фасад поверх пулируемой фабрики для Migrator и интеграционных тестов:
services.AddScoped(provider =>
    provider.GetRequiredService<IDbContextFactory<CatalogDbContext>>().CreateDbContext());

// Stateless кодеки и часы — строго Singleton (нулевые аллокации на каждый запрос):
services.TryAddSingleton(TimeProvider.System);
services.TryAddSingleton<ICatalogCursorCodec, CatalogCursorCodec>();
services.TryAddSingleton(static _ => new ProductEventCodec());
```

### 3.3. Application-слой `Order`: Singleton-валидаторы + Transient CQRS-обработчики + `Scrutor`

```csharp
// Реальный код: backend/services/Order/src/Core/ProductsFlow.Order.Application/Inject.cs

// ПОЧЕМУ Singleton для FluentValidation: правила валидации компилируются в Expression Trees 1 раз.
services.Scan(scan => scan
    .FromAssemblies(typeof(Inject).Assembly)
    .AddClasses(classes => classes.AssignableTo(typeof(IValidator<>)), publicOnly: false)
    .AsImplementedInterfaces()
    .WithSingletonLifetime());

// ПОЧЕМУ Transient + Scrutor Decorators (Logging -> Metrics -> Validation -> Handler):
// обработчики stateless (получают Singleton ICheckoutUnitOfWorkFactory), а Scrutor оборачивает их
// без MediatR и без reflection-диспетчеризации в рантайме!
services.AddTransient<ICommandHandler<CheckoutCommand, OrderView>, CheckoutCommandHandler>();
services.Decorate<ICommandHandler<CheckoutCommand, OrderView>, ValidationCommandHandlerDecorator<CheckoutCommand, OrderView>>();
services.Decorate<ICommandHandler<CheckoutCommand, OrderView>, MetricsCommandHandlerDecorator<CheckoutCommand, OrderView>>();
services.Decorate<ICommandHandler<CheckoutCommand, OrderView>, LoggingCommandHandlerDecorator<CheckoutCommand, OrderView>>();
```

### 3.4. Безопасный мост `Singleton → Scoped` в воркерах и UnitOfWork-фабриках

```csharp
// Реальный код: backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Timeouts/OrderSagaTimeoutWorker.cs
public sealed class OrderSagaTimeoutWorker(
    IServiceScopeFactory scopes, // ПОЧЕМУ IServiceScopeFactory, а не OrderSagaTimeoutDispatcher напрямую:
    OrderSagaOptions options,    // BackgroundService — Singleton, а Dispatcher зависит от Scoped OrderSagaDbContext!
    ILogger<OrderSagaTimeoutWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.TimeoutPollInterval);
        do
        {
            try
            {
                // ПОЧЕМУ CreateAsyncScope (а не CreateScope):
                // DbContext и NpgsqlTransaction реализуют IAsyncDisposable — асинхронное закрытие
                // не блокирует поток ThreadPool и не падает на pure-IAsyncDisposable сервисах.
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

А в `PostgresCheckoutUnitOfWorkFactory.cs` и `PostgresCatalogUnitOfWorkFactory.cs` реализована дополнительная страховка от утечки scope при ошибке до возврата UnitOfWork:

```csharp
// Реальный код: backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Transactions/PostgresCheckoutUnitOfWorkFactory.cs
var scope = scopeFactory.CreateAsyncScope();
try
{
    var services = scope.ServiceProvider;
    services.GetRequiredService<OrderTransactionContext>().TraceContext = traceContext;
    var context = services.GetRequiredService<OrderDbContext>();
    var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
    return new PostgresCheckoutUnitOfWork(scope, transaction, ...);
}
catch
{
    // ПОЧЕМУ catch + DisposeAsync: если BeginTransactionAsync упал,
    // вызывающий код ещё не получил UnitOfWork — освобождаем scope сами, чтобы не утекли ресурсы!
    await scope.DisposeAsync();
    throw;
}
```

## 4. Четыре опасные ловушки DI и как от них защищается CommerceFlow

1. **Captive Dependency внутри лямбда-фабрики:**
   `ValidateOnBuild = true` статически проверяет конструкторы, но **не видит** вызовов `sp.GetRequiredService<OrderDbContext>()` внутри лямбды `AddSingleton<IFoo>(sp => ...)`. Защита: включать **оба** флага (`ValidateScopes = true, ValidateOnBuild = true`) и гонять DI-тесты, резолвящие реальные графы всех хостов (`CatalogStep5HostsTests.cs`, `OrderDependencyInjectionIntegrationTests.cs`).
2. **Typed `HttpClient` внутри `Singleton`:**
   `services.AddHttpClient<ICatalogClient, HttpCatalogClient>()` регистрирует `HttpCatalogClient` как **`Transient`**. Если заинжектить его в `Singleton`, он навсегда «заморозит» первый `HttpMessageHandler`, сломав ротацию DNS по `HandlerLifetime` (2 минуты)! В `Singleton` нужно инжектить `IHttpClientFactory` и вызывать `CreateClient("catalog")` либо делать клиент не-синглтонным.
3. **`IOptions<T>` (наблюдатель за настройками (Singleton) — слово Monitor подчёркивает живое отслеживание изменений (ротация ключей), в отличие от Scoped Snapshot) vs `IOptionsSnapshot<T>` (Scoped-снимок конфигурации — перечитывается для нового запроса, но остаётся неизменным в ходе текущего запроса) vs `IOptionsMonitor<T>`:**
   - `IOptions<T>` — **Singleton**, читает конфиг один раз на старте (нет hot-reload);
   - `IOptionsSnapshot<T>` — **Scoped**, пересчитывает конфиг на каждый запрос (нельзя в `Singleton`!);
   - `IOptionsMonitor<T>` — **Singleton** с `.CurrentValue` и `.OnChange(...)` — идеальный выбор для `BffSessionCipher` (шифратор сессий BFF — слово Cipher (в отличие от Hasher) означает обратимое шифрование в обе стороны (AES-256-GCM)) и `BffOriginCsrfValidator` (валидатор Origin и CSRF-токена — суффикс Validator гарантирует чистую проверку без изменения состояния) ради ротации ключей без рестарта подов.
4. **Недостаточный `ValidateOnBuild` (проверить зависимости при сборке контейнера — OnBuild фиксирует принцип fail-fast на старте, а не при первом запросе) по умолчанию в Production:**
   В ASP.NET Core `ValidateScopes` (проверка границ DI-скоупов — мгновенно бросает исключение при попытке получить Scoped-сервис из Singleton или root-провайдера) и `ValidateOnBuild` включены по умолчанию **только в `Development`**. В CommerceFlow проверка DI-графов всех 20+ хостов (API, OutboxWorker, SagaWorker, ReadModelWorker, SearchWorker, Migrator) зафиксирована автоматическими тестами на каждом `dotnet test`.

## 5. Как это проверяется в автотестах (пример матрицы)

| Тестовый класс | Что проверяет | Зачем нужен на CI |
| --- | --- | --- |
| `OrderDependencyInjectionIntegrationTests.cs` | Полная сборка DI-контейнера `Order` с `ValidateScopes = true, ValidateOnBuild = true` | Ловит Captive Dependency и забытые регистрации до деплоя |
| `CatalogStep5HostsTests.cs` | Сборка DI всех **6 хостов** `Catalog` (API, Migrator, Outbox/Owner/ReadModel/Search Workers) | Гарантирует, что read-воркеры не тянут Write `DbContext`, а все зависимости резолвятся |
| `OrderApplicationDependencyInjectionTests.cs` | Регистрация всех `IValidator<T>` как `Singleton` и порядок 3 декораторов Scrutor | Не даёт случайно перепутать порядок `Logging → Metrics → Validation → Handler` |

## 6. Код в проекте ProductsFlow

- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Inject.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Inject.cs) — реальная регистрация Singleton `NpgsqlDataSource`, `AddDbContextFactory<OrderDbContext>`, Scoped репозиториев и Singleton `ICheckoutUnitOfWorkFactory`.
- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Infrastructure/Inject.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Infrastructure/Inject.cs) — `AddPooledDbContextFactory<CatalogDbContext>` и Scoped-фасад поверх пула.
- [`backend/services/Order/src/Core/ProductsFlow.Order.Application/Inject.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Core/ProductsFlow.Order.Application/Inject.cs) — Singleton `IValidator<T>`, Transient `ICommandHandler<,>` и 3-слойные декораторы Scrutor.
- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Inject.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Inject.cs) — изолированный `OrderSagaDbContext` + MassTransit Outbox + `AddHostedService<OrderSagaTimeoutWorker>()`.
- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Timeouts/OrderSagaTimeoutWorker.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Timeouts/OrderSagaTimeoutWorker.cs) — паттерн `BackgroundService` + `IServiceScopeFactory.CreateAsyncScope()`.
- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Transactions/PostgresCheckoutUnitOfWorkFactory.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Transactions/PostgresCheckoutUnitOfWorkFactory.cs) — фабрика изолированных транзакций с `catch { await scope.DisposeAsync(); }`.
- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Infrastructure/Transactions/PostgresCatalogUnitOfWorkFactory.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Infrastructure/Transactions/PostgresCatalogUnitOfWorkFactory.cs) — создание scope с общим пулируемым `CatalogDbContext` и `CatalogOperationContext`.
- [`backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OrderDependencyInjectionIntegrationTests.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OrderDependencyInjectionIntegrationTests.cs) — CI-проверка DI-графа `Order`.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. Как я выбираю время жизни сервиса в DI (~1 мин).**
> «Я выбираю lifetime не по привычке, а по двум вопросам: есть ли у объекта изменяемое состояние на операцию и сколько стоит его создание. Всё тяжёлое и потокобезопасное — `NpgsqlDataSource` (корневой пул подключений PostgreSQL (Singleton) — владеет физическими TCP-сокетами и кэшем подготовленных запросов), `IConnectionMultiplexer`, счётчики метрик OpenTelemetry, скомпилированные валидаторы `FluentValidation`, `TimeProvider` (абстракция времени в .NET 8+ — позволяет подменять реальные часы на FakeTimeProvider в юнит-тестах без Thread.Sleep) и кодеки — регистрирую строго как `Singleton`. Всё, что разделяет транзакцию, `ChangeTracker` или контекст трассировки внутри одной операции — `DbContext`, репозитории, `OrderTransactionContext` — строго `Scoped`. А `Transient` оставляю для лёгких stateless-хендлеров и обёрток, обязательно проверяя, не реализуют ли они `IDisposable`, чтобы не словить утечку в `_disposables` корневого скоупа».
>
> **2. Как это реально собрано в `Order` и `Catalog` (CommerceFlow) (~1.5 мин).**
> «В `Order.Infrastructure/Inject.cs` мы регистрируем один `Singleton` `NpgsqlDataSource` на пул соединений, а поверх него — `AddDbContextFactory<OrderDbContext>` и `Scoped`-репозитории (`ICartRepository`, `IOrderRepository`, `IIdempotencyKeyRepository`), чтобы в рамках одного Unit of Work они работали с одним и тем же `OrderDbContext` и одной транзакцией. В `Catalog.Infrastructure/Inject.cs` под высокий RPS мы пошли дальше и взяли `AddPooledDbContextFactory<CatalogDbContext>`, чтобы переиспользовать инстансы контекста. А в `Order.Application/Inject.cs` валидаторы `IValidator<T>` зарегистрированы как `Singleton` (Expression Trees компилируются один раз), тогда как CQRS-обработчики — `Transient` поверх `Singleton`-фабрики `ICheckoutUnitOfWorkFactory`, обёрнутые `Scrutor` в `Logging → Metrics → Validation → Handler`».
>
> **3. Мост из `Singleton` в `Scoped`: воркеры и фабрики (~1 мин).**
> «Самая частая ошибка в бэкенде — Captive Dependency, когда `BackgroundService` (он всегда `Singleton`) принимает в конструктор `DbContext` или `Scoped`-сервис. У нас в `OrderSagaTimeoutWorker` (фоновый воркер таймаутов саги — Worker отвечает за цикл опроса (Singleton), а Dispatcher выполняет одну итерацию внутри Scoped-контекста) и в `PostgresCheckoutUnitOfWorkFactory` (фабрика Unit of Work для PostgreSQL — суффикс Factory объясняет, почему класс зарегистрирован как Singleton: он сам создаёт новый AsyncScope на каждую транзакцию) вместо этого инжектится `IServiceScopeFactory`. На каждый тик или транзакцию мы открываем `await using var scope = scopes.CreateAsyncScope()` — именно `CreateAsyncScope` (создать асинхронную область видимости DI — слово Async в середине указывает на тип возвращаемого AsyncServiceScope (для await using)), потому что `DbContext` и `NpgsqlTransaction` реализуют `IAsyncDisposable`, и синхронный `CreateScope().Dispose()` либо устроит sync-over-async, либо упадёт на чисто асинхронном ресурсе».
>
> **4. `HttpClient`, `IOptionsMonitor` и физическая изоляция контекстов (~1 мин).**
> «Две тонкости, про которые часто спрашивают на Senior-интервью. Первая — Typed `HttpClient` из `AddHttpClient<T>` имеет lifetime `Transient`, и его нельзя инжектить в `Singleton`, иначе он заморозит первый `SocketsHttpHandler` и перестанет обновлять DNS. Вторая — для живой ротации ключей шифрования сессий в `BffSessionCipher` (Singleton) мы используем `IOptionsMonitor<T>`, а не `IOptionsSnapshot<T>` (он Scoped). Плюс в `Order` мы разнесли `OrderDbContext` и `OrderSagaDbContext` по разным БД, чтобы поллинг саги физически не конкурировал с API».
>
> **5. Механическая защита DI на CI (~0.5 мин).**
> «Так как в ASP.NET Core `ValidateScopes` и `ValidateOnBuild` по умолчанию работают только в Development, мы проверяем сборку полных DI-графов всех хостов автотестами (`OrderDependencyInjectionIntegrationTests`, `CatalogStep5HostsTests`) на каждом коммите. Это ловит Captive Dependency и пропущенные регистрации за секунды на CI, а не ночью в продакшене».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `Transient + IDisposable` | «Что произойдёт, если `Singleton` 1000 раз вызовет `serviceProvider.GetRequiredService<MyTransientDisposable>()`?» | Root Scope сложит все 1000 экземпляров в внутренний `_disposables` и не отпустит их до остановки приложения — классическая утечка памяти. Нужно либо создавать `CreateAsyncScope()`, либо выносить владение ресурсом наружу. |
| `ValidateOnBuild` | «Какой баг DI проскочит мимо `ValidateOnBuild = true`?» | Захват `Scoped`-сервиса внутри ручной лямбды `AddSingleton(sp => new Foo(sp.GetRequiredService<DbContext>()))`, открытые дженерики и неиспользуемые фабрики — поэтому нужны `ValidateScopes = true` и интеграционный smoke-тест резолва. |
| `CreateAsyncScope` | «Что будет при вызове синхронного `using var scope = factory.CreateScope()`, если внутри есть сервис только с `IAsyncDisposable`?» | Контейнер выбросит `InvalidOperationException: Type '...' only implements IAsyncDisposable. Use DisposeAsync to dispose the container`. |
| `AddPooledDbContextFactory` | «Можно ли передать Scoped-сервис (например `ICurrentUser`) в конструктор пулируемого `DbContext`?» | Нет — пулируемый `DbContext` живёт дольше одного scope и сбрасывается между запросами; дополнительные per-request поля вроде `RequestTenantId` нужно выставлять и очищать явно (как в `PostgresCatalogUnitOfWorkFactory`). |
| `Scrutor` vs `MediatR` | «Зачем декорировать `ICommandHandler<,>` через `Scrutor` вместо `MediatR`?» | Типобезопасный прямой вызов конкретного хендлера без скрытой маршрутизации и reflection-посредника, явный порядок декораторов в коде (`Logging → Metrics → Validation → Handler`) и нулевые лицензионные/рантайм-накладные расходы. |
