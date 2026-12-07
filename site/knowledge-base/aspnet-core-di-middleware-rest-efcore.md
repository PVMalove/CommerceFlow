# ASP.NET Core & EF Core база: DI, Middleware, REST/ProblemDetails и трекинг EF Core

Базовый конспект уровня **Junior и Middle** по веб-фреймворку ASP.NET Core и ORM Entity Framework Core. Внутри разобраны жизненные циклы DI (`Transient`, `Scoped`, `Singleton`), ловушка Captive Dependency, конвейер Middleware и фильтры, коды REST и RFC 9457 `ProblemDetails` (единый стандарт ответа об ошибке по RFC 9457: машиночитаемый JSON вместо произвольных строк), а также Change Tracker в EF Core (`AsNoTracking`, режим без отслеживания изменений, где префикс `As` в LINQ и EF означает смену способа трактовки запроса без его немедленного выполнения, `SaveChanges` и миграции).

## 1. Dependency Injection: 3 времени жизни и Captive Dependency

| Lifetime | Когда создаётся экземпляр | Типичные примеры в .NET | Опасность при неверном выборе |
| --- | --- | --- | --- |
| **`Transient`** | При каждом запросе из контейнера. | Лёгкие stateless-валидаторы, мапперы без состояния. | Избыточные аллокации. Если тип реализует `IDisposable`, контейнер держит ссылку до конца scope (утечка памяти в root scope). |
| **`Scoped`** | Один раз на HTTP-запрос (или вручную созданный `IServiceScope`). | `DbContext`, Unit of Work, репозитории, контекст текущего пользователя. | Нельзя инжектить в `Singleton`. |
| **`Singleton`** | Один раз на всё время жизни приложения. | Кэши (`IMemoryCache`), `NpgsqlDataSource`, конфиги, `IConnectionMultiplexer` (Redis), счётчики метрик. | Должен быть строго потокобезопасным. |

```csharp
// Включаем проверку границ скоупов и графа зависимостей на старте,
// чтобы ошибка Captive Dependency падала при сборке контейнера, а не в проде.
builder.Host.UseDefaultServiceProvider(options =>
{
    options.ValidateScopes = true;
    options.ValidateOnBuild = true;
});

// BackgroundService регистрируется как Singleton, поэтому Scoped-сервис DbContext
// нельзя принимать в конструктор. Инжектируем IServiceScopeFactory.
public sealed class OutboxWorker(IServiceScopeFactory scopeFactory) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            // Открываем новый DI-скоуп на каждую итерацию, чтобы DbContext освобождался сразу.
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();

            await ProcessBatchAsync(db, stoppingToken);
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
        }
    }
}
```

> **Главная ошибка:** внедрить `Scoped`-зависимость вроде `DbContext` (контекст EF Core, экземпляры которого на высокой нагрузке переиспользуют через пулируемую фабрику `Pooled` для экономии аллокаций в `Gen0`) напрямую в конструктор `Singleton` или фонового `BackgroundService`. Такой `DbContext` перестаёт освобождаться после запроса и делится между параллельными потоками, вызывая гонки, утечку памяти и ошибку `A second operation was started on this context`. Всегда включайте `ValidateScopes` и `ValidateOnBuild` (и проверяйте DI-граф интеграционным тестом), а в фоновых воркерах создавайте scope через `IServiceScopeFactory`.

- **Captive Dependency (Захваченная зависимость):** возникает, когда долгоживущий `Singleton` удерживает `Scoped`-сервис. В Development ASP.NET Core включает `ValidateScopes = true` и `ValidateOnBuild = true` по умолчанию, но для продакшена их стоит включать явно или проверять автотестом.
- **Фоновый `BackgroundService` (`Singleton`):** для работы с `DbContext` в воркере инжектируйте `IServiceScopeFactory` и открывайте `using var scope = _scopeFactory.CreateScope();` (или `await using var scope = _scopeFactory.CreateAsyncScope();`) на каждую итерацию.

## 2. Конвейер Middleware vs фильтры и порядок регистрации

Запрос проходит Middleware по принципу «матрёшки» (Russian Doll). Каждый компонент выполняет код до `await next(context)`, после него или делает **short-circuit** (возвращает ответ сразу, не передавая управление дальше).

Рекомендуемый порядок регистрации в продакшене:

```text
ForwardedHeaders → ExceptionHandler / RequestContext → HTTPS/CORS → Routing
→ Authentication → Authorization → RateLimiter → Endpoints (Minimal API / Controllers)
```

Middleware работает на уровне сырого `HttpContext` для всех запросов, включая статику, healthchecks и Minimal API. Фильтры MVC (`Authorization`, `Resource`, `Action`, `Exception`, `Result`) видят метаданные контроллера, model binding и `ActionExecutingContext`, но не запускаются для Minimal API (там применяют `IEndpointFilter`).

## 3. REST API, статусы и RFC 9457 `ProblemDetails`

- **Идемпотентность HTTP-методов:** `GET`, `HEAD` и `OPTIONS` безопасны и идемпотентны. `PUT` и `DELETE` меняют состояние, но остаются идемпотентными. `POST` и `PATCH` по умолчанию не идемпотентны, поэтому для защиты от дублей требуют `Idempotency-Key` (ключ идемпотентности, защищающий от дублей при ретраях, где суффикс `_v2` в `fingerprint_v2` позволяет бесшовно мигрировать алгоритм хеширования).
- **Основные коды ответа:** `200 OK`, `201 Created` (с `Location`), `202 Accepted` (асинхронная сага), `204 No Content`, `400` и `422` (ошибка формата и бизнес-валидации), `401 Unauthorized` (не аутентифицирован), `403 Forbidden` (нет прав), `404 Not Found`, `409 Conflict` (устаревшая версия или дубль), `429 Too Many Requests`, `503 Service Unavailable`.
- **RFC 9457 `ProblemDetails`:** единый машиночитаемый формат ошибок (`type`, `title`, `status`, `detail`, `instance`, `traceId`) без утечки stack trace наружу.

## 4. EF Core под капотом: Change Tracker, `AsNoTracking` и `SaveChanges`

```csharp
// Чтение без изменения сущностей: отключаем Change Tracker ради экономии RAM и CPU.
var deals = await db.Deals
    // AsNoTracking() убирает сохранение снимков сущностей в памяти контекста.
    .AsNoTracking()
    // Фильтрация выполняется на стороне PostgreSQL по индексу branch_id.
    .Where(d => d.BranchId == branchId)
    // Сортируем и отсекаем лишние строки на уровне БД (ORDER BY + LIMIT 50).
    .OrderByDescending(d => d.CreatedAt)
    .Take(50)
    // Проекция в плоский DTO запрашивает из таблицы только 4 нужные колонки.
    .Select(d => new DealListItemDto(d.Id, d.DealNo, d.Status, d.TotalAmount))
    // Материализуем выборку один раз с поддержкой отмены запроса.
    .ToListAsync(ct);
```

- **Состояния сущности (`EntityState`):** `Detached`, `Added` (`INSERT`), `Unchanged`, `Modified` (`UPDATE` только изменённых колонок) и `Deleted` (`DELETE`).
- **`AsNoTracking()` и `Select(...)`:** при проекции в DTO трекер вообще не создаёт снимков сущностей. При загрузке самих сущностей только для чтения вызов `AsNoTracking()` убирает накладные расходы Change Tracker.
- **`SaveChangesAsync()`:** оборачивает накопленные изменения в одну транзакцию (если внешняя транзакция не открыта) и отправляет SQL-команды батчем.
- **Частые проблемы EF Core:**
  - Запросы `N+1` из-за ленивой загрузки или запросов в цикле.
  - **Cartesian Explosion** при нескольких `.Include()` коллекций `1:N`, которую устраняют через `.AsSplitQuery()`.
  - Использование `UseInMemoryDatabase()` в тестах вместо реальной БД: провайдер в памяти не проверяет SQL, блокировки и уникальные индексы.

## 5. Как это выглядит в БД (пример строк)

Таблица `__EFMigrationsHistory` (история применённых миграций) и таблица `orders` (строки после `SaveChangesAsync`):

| Таблица | Ключ | Основные столбцы | Зачем важно знать |
| --- | --- | --- | --- |
| `__EFMigrationsHistory` | `20261130153000_OrderOutboxLease` | `ProductVersion = '10.0.0'` | Гарантирует, что `Migrator`-хост применит миграцию ровно один раз. |
| `orders` | `7c1a…01` | `status = 'Pending'`, `cart_version = 4`, `total_amount = 9450000` | EF Core формирует точечный `UPDATE` только по изменённым колонкам. |

## 6. Код в проекте ProductsFlow

- [`backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Program.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Program.cs): сборка конвейера Middleware и регистрация сервисов Storefront API.
- [`backend/libs/ProductsFlow.Observability/Middleware/RequestContextMiddleware.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Middleware/RequestContextMiddleware.cs): собственный Middleware для корреляции запросов.
- [`backend/libs/ProductsFlow.Kernel.Platform/Http/ApiErrors.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Platform/Http/ApiErrors.cs): единый маппинг доменных ошибок в HTTP-ответы и `ProblemDetails`.
- [`backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OrderDependencyInjectionIntegrationTests.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OrderDependencyInjectionIntegrationTests.cs): автотест проверки DI-графа Order на Captive Dependency.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. Жизненные циклы DI и Captive Dependency (~1.5 мин).**
> «Встроенный DI-контейнер ASP.NET Core управляет тремя временами жизни. `Transient` создаёт новый объект на каждый запрос из контейнера, `Scoped` живёт один HTTP-запрос (или ручной scope), а `Singleton` создаётся один раз на всё время жизни процесса. На код-ревью я всегда проверяю **Captive Dependency**, когда `Singleton` захватывает `Scoped`-сервис вроде `DbContext`. Тогда один экземпляр `DbContext` делится между параллельными HTTP-запросами, накапливает отслеживаемые сущности до утечки памяти и падает на конкурентных операциях. Мы защищаемся механически: включаем `ValidateScopes` (проверка границ DI-скоупов: сразу бросает исключение при попытке получить `Scoped`-сервис из `Singleton` или root-провайдера) и `ValidateOnBuild` (проверка зависимостей при сборке контейнера: суффикс `OnBuild` фиксирует принцип fail-fast на старте, а не при первом запросе), держим автотест DI-графа (как в `OrderDependencyInjectionIntegrationTests`), а в фоновых `BackgroundService` (базовый класс фоновой службы-синглтона в .NET для длительных циклов обработки) открываем явный `IServiceScopeFactory.CreateScope()` на каждую итерацию».
>
> **2. Конвейер Middleware (~1 мин).**
> «HTTP-запрос проходит конвейер Middleware как матрёшку: код до `next` работает на входе, код после `next` работает на обратном пути ответа, а любой слой может прервать цепочку и сразу вернуть ответ вроде `401`, `403` или `429`. Порядок регистрации принципиален: `ForwardedHeaders` обязан стоять до `RateLimiter`, иначе за Kubernetes Ingress все клиенты поделят один IP балансировщика. Обработчик исключений стоит на самом верху, чтобы перехватывать сбои всех внутренних слоёв, а `Authentication` всегда идёт до `Authorization`. В отличие от MVC-фильтров, Middleware работает на уровне `HttpContext` для всех эндпоинтов, включая Minimal API».
>
> **3. REST и контракты ошибок (~1 мин).**
> «В проектировании API мы соблюдаем семантику HTTP и стандарт **RFC 9457 `ProblemDetails`**. Вместо голых строк или утечки внутренних исключений сервис возвращает структурированный ответ с `status`, `title`, кодом доменной ошибки и `traceId`. Мы разделяем `401` (клиент не аутентифицирован) и `403` (клиент известен, но прав нет), возвращаем `409 Conflict` при гонке версий и `422` при нарушении бизнес-правил. Для неидемпотентных мутаций вроде `POST /checkout` требуем `Idempotency-Key`».
>
> **4. EF Core и производительность (~1.5 мин).**
> «В EF Core за отслеживание отвечает **Change Tracker**: он хранит снимки загруженных сущностей и при `SaveChangesAsync()` строит точечный `UPDATE` только по изменённым колонкам в одной транзакции. Для записи это удобно, но на чистом чтении трекер тратит RAM и CPU. Поэтому на чтении мы добавляем `AsNoTracking()` или проецируем данные в DTO через `Select(...)`, а тяжёлые отчёты и пакетные выборки пишем на Dapper. При загрузке нескольких дочерних коллекций через `Include()` мы следим за Cartesian Explosion и включаем `AsSplitQuery()` (разделённый SQL-запрос в EF Core, устраняющий Cartesian Explosion при нескольких `Include` за счёт 2-3 отдельных `SELECT`). Миграции никогда не запускаем из API-подов при масштабировании: их применяет отдельный `Migrator`-хост до выкатки новых реплик, чтобы исключить гонку DDL».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `ValidateOnBuild` / DI | «Чем `IOptions<T>`, `IOptionsSnapshot<T>` и `IOptionsMonitor<T>` отличаются?» | `IOptions` регистрируется как Singleton и читается один раз на старте. `IOptionsSnapshot` работает как Scoped и перечитывает конфиг на каждый запрос. `IOptionsMonitor` остаётся Singleton с `CurrentValue` и подпиской `OnChange`, что подходит для `BackgroundService`. |
| `ForwardedHeaders` и `RateLimiter` | «Как защититься от подделки `X-Forwarded-For`?» | Очистить настройки по умолчанию и явно указать `KnownNetworks` (подсеть Ingress) вместе с `ForwardLimit = 1`. Подробнее: `security-keycloak-token-exchange-middleware.md`. |
| `SaveChangesAsync` / трекинг | «Что такое `DbUpdateConcurrencyException` и как его настроить?» | Оптимистическая блокировка через `.IsRowVersion()` (`xmin` в PostgreSQL, `rowversion` в MS SQL) или `.IsConcurrencyToken()` на явной колонке `version`. Подробнее: `saga-checkout-optimistic-concurrency.md`. |
| `AsSplitQuery` | «Какой компромисс у `AsSplitQuery()`?» | Вместо одного крупного `JOIN` база выполняет несколько отдельных `SELECT`. Под уровнем изоляции `Read Committed` данные между ними могут измениться, поэтому для строгого снимка нужна транзакция `Repeatable Read`. |
| Миграции EF Core | «Как переименовать или удалить колонку без даунтайма?» | Применяют паттерн **Expand & Contract** в 2-3 релиза через отдельный `PreSync` Migrator Job. Подробнее: `ddd-grpc-redis-testing-cicd.md`. |
