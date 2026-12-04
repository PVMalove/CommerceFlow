# ASP.NET Core & EF Core база: DI, Middleware, REST/ProblemDetails и трекинг EF Core

Базовый конспект уровня **Junior → Middle** по веб-фреймворку ASP.NET Core и ORM Entity Framework Core: жизненные циклы DI (`Transient`, `Scoped`, `Singleton`), ловушка Captive Dependency, конвейер Middleware и фильтры, REST-коды и RFC 9457 `ProblemDetails` (единый стандарт ответа об ошибке (RFC 9457) — машиночитаемый JSON вместо произвольных строк), а также Change Tracker в EF Core (`AsNoTracking` (в режиме без отслеживания изменений — префикс As в LINQ/EF означает смену способа трактовки запроса без его немедленного выполнения), `SaveChanges`, миграции).

## 1. Dependency Injection: 3 времени жизни и Captive Dependency

| Lifetime | Когда создаётся экземпляр | Типичные примеры в .NET | Опасность при неверном выборе |
| --- | --- | --- | --- |
| **`Transient`** | При каждом запросе из контейнера. | Лёгкие stateless-валидаторы, мапперы без состояния. | Избыточные аллокации; если реализует `IDisposable`, контейнер держит ссылку до конца scope (утечка памяти в root scope!). |
| **`Scoped`** | Один раз на HTTP-запрос (или вручную созданный `IServiceScope`). | `DbContext`, Unit of Work, репозитории, контекст текущего пользователя. | Нельзя инжектить в `Singleton`! |
| **`Singleton`** | Один раз на всё время жизни приложения. | Кэши (`IMemoryCache`), `NpgsqlDataSource`, конфиги, `IConnectionMultiplexer` (Redis), счётчики метрик. | Должен быть строго потокобезопасен. |

- **Captive Dependency (Захваченная зависимость):** если `Singleton` получает `Scoped`-сервис (например, `DbContext` (пулируемая фабрика DbContext — Pooled переиспользует инстансы контекста на highload, экономя аллокации Gen0)) через конструктор, `DbContext` перестаёт освобождаться после запроса и начинает использоваться параллельными потоками → гонки, утечка памяти и падение EF Core (`A second operation was started on this context`).
- **Механическая защита:** в ASP.NET Core в Development по умолчанию (а на проде лучше включать явно или проверять интеграционным тестом DI!) работают `ValidateScopes = true` и `ValidateOnBuild = true` — приложение упадёт сразу на старте, а не ночью в проде.
- **Фоновый `BackgroundService` (`Singleton`):** чтобы использовать `DbContext` в воркере, инжектируйте `IServiceScopeFactory` и открывайте `using var scope = _scopeFactory.CreateScope();` на каждую итерацию.

## 2. Конвейер Middleware vs фильтры и порядок регистрации

Запрос проходит Middleware по принципу «матрёшки» (Russian Doll): каждый шаг может выполнить код до `await next(context)`, после него или сделать **short-circuit** (вернуть ответ сразу, не вызывая следующий шаг).

Рекомендуемый порядок в продакшене:

```text
ForwardedHeaders → ExceptionHandler / RequestContext → HTTPS/CORS → Routing
→ Authentication → Authorization → RateLimiter → Endpoints (Minimal API / Controllers)
```

- **Middleware vs MVC Filters:** Middleware работает на уровне сырого `HttpContext` для **всех** запросов (включая статику, healthchecks, Minimal API). Фильтры MVC (`Authorization`, `Resource`, `Action`, `Exception`, `Result`) знают про метаданные контроллера, model binding и `ActionExecutingContext`, но не запускаются для Minimal API (там используются `IEndpointFilter`).

## 3. REST API, статусы и RFC 9457 `ProblemDetails`

- **Идемпотентность HTTP-методов:** `GET`, `HEAD`, `OPTIONS` — безопасные и идемпотентные; `PUT`, `DELETE` — идемпотентные; `POST`, `PATCH` — не идемпотентные по умолчанию (для защиты от дублей нужен `Idempotency-Key` (ключ идемпотентности — защищает от дублей при ретраях; суффикс _v2 в fingerprint_v2 позволяет бесшовно мигрировать алгоритм хеширования)).
- **Ключевые коды:** `200 OK`, `201 Created` (с `Location`), `202 Accepted` (асинхронная сага), `204 No Content`, `400`/`422` (ошибка формата / бизнес-валидации), `401 Unauthorized` (не аутентифицирован), `403 Forbidden` (нет прав), `404 Not Found`, `409 Conflict` (устаревшая версия / дубль), `429 Too Many Requests`, `503 Service Unavailable`.
- **RFC 9457 `ProblemDetails`:** единый машиночитаемый формат ошибок (`type`, `title`, `status`, `detail`, `instance`, `traceId`), без утечки stack trace наружу.

## 4. EF Core под капотом: Change Tracker, `AsNoTracking` и `SaveChanges`

```csharp
// Чтение без изменения сущностей: выключаем Change Tracker — экономим RAM и CPU
var deals = await db.Deals
    .AsNoTracking()
    .Where(d => d.BranchId == branchId)
    .OrderByDescending(d => d.CreatedAt)
    .Take(50)
    .Select(d => new DealListItemDto(d.Id, d.DealNo, d.Status, d.TotalAmount))
    .ToListAsync(ct);
```

- **Состояния сущности (`EntityState`):** `Detached`, `Added` (`INSERT`), `Unchanged`, `Modified` (`UPDATE` только изменённых колонок), `Deleted` (`DELETE`).
- **`AsNoTracking()` vs `Select(...)`:** при проекции в DTO трекер вообще не создаёт снимков сущностей; при загрузке сущностей «только почитать» `AsNoTracking()` убирает издержки Change Tracker.
- **`SaveChangesAsync()`** оборачивает все накопленные изменения в одну транзакцию (если внешняя транзакция не открыта) и отправляет команды батчем.
- **Типичные грабли EF Core:**
  - `N+1` из-за ленивой загрузки или запросов в цикле;
  - **Cartesian Explosion** при нескольких `.Include()` коллекций `1:N` → решается `.AsSplitQuery()`;
  - Использование `UseInMemoryDatabase()` в тестах вместо реальной БД (не проверяет SQL, блокировки и уникальные индексы).

## 5. Как это выглядит в БД (пример строк)

Таблица `__EFMigrationsHistory` (история применённых миграций) и `orders` (строки после `SaveChangesAsync`):

| Таблица | Ключ | Основные столбцы | Зачем важно знать |
| --- | --- | --- | --- |
| `__EFMigrationsHistory` | `20261130153000_OrderOutboxLease` | `ProductVersion = '10.0.0'` | Гарантирует, что миграция применится ровно один раз в `Migrator`-хосте. |
| `orders` | `7c1a…01` | `status = 'Pending'`, `cart_version = 4`, `total_amount = 9450000` | Обновляется точечным `UPDATE` только по изменённым колонкам. |

## 6. Код в проекте ProductsFlow

- [`backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Program.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Program.cs) — реальная сборка конвейера Middleware и регистрация сервисов Storefront API.
- [`backend/libs/ProductsFlow.Observability/Middleware/RequestContextMiddleware.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Middleware/RequestContextMiddleware.cs) — пример собственного Middleware для корреляции запросов.
- [`backend/libs/ProductsFlow.Kernel.Platform/Http/ApiErrors.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Platform/Http/ApiErrors.cs) — единый маппинг доменных ошибок в HTTP-ответы и `ProblemDetails`.
- [`backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OrderDependencyInjectionIntegrationTests.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OrderDependencyInjectionIntegrationTests.cs) — автотест проверки DI-графа Order на Captive Dependency.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. Жизненные циклы DI и Captive Dependency (~1.5 мин).**
> «В ASP.NET Core встроенный DI-контейнер управляет тремя временами жизни: `Transient` создаёт новый объект на каждый запрос из контейнера, `Scoped` живёт ровно один HTTP-запрос (или ручной scope), а `Singleton` — один на всё время жизни процесса. Главный баг, который я всегда проверяю на ревью — **Captive Dependency**, когда `Singleton` захватывает `Scoped`-сервис вроде `DbContext`. В итоге один экземпляр `DbContext` начинает разделяться между параллельными HTTP-запросами, накапливает отслеживаемые сущности до утечки памяти и падает на параллельных операциях. Защищаемся механически: включаем `ValidateScopes` (проверка границ DI-скоупов — мгновенно бросает исключение при попытке получить Scoped-сервис из Singleton или root-провайдера) и `ValidateOnBuild` (проверить зависимости при сборке контейнера — OnBuild фиксирует принцип fail-fast на старте, а не при первом запросе), пишем автотест валидации DI-графа (как в `OrderDependencyInjectionIntegrationTests`), а в фоновых `BackgroundService` (абстракция времени в .NET 8+ — позволяет подменять реальные часы на FakeTimeProvider в юнит-тестах без Thread.Sleep) всегда открываем явный `IServiceScopeFactory.CreateScope()` на каждую итерацию».
>
> **2. Конвейер Middleware (~1 мин).**
> «HTTP-запрос проходит через конвейер Middleware как через матрёшку: код до `next` выполняется на входе, код после `next` — на обратном пути ответа, а любой слой может коротко замкнуть цепочку и сразу вернуть ответ — например, `401`, `403` или `429`. Порядок здесь критичен: `ForwardedHeaders` обязан стоять до `RateLimiter`, иначе за Kubernetes Ingress все клиенты поделят один IP балансировщика; обработчик исключений стоит на самом верху, чтобы поймать сбои всех внутренних слоёв; а `Authentication` идёт строго до `Authorization`. В отличие от MVC-фильтров, Middleware работает на уровне `HttpContext` для всех эндпоинтов, включая Minimal API».
>
> **3. REST и контракты ошибок (~1 мин).**
> «В проектировании API мы придерживаемся семантики HTTP и формата **RFC 9457 `ProblemDetails`**: вместо голых строк или утечки внутренних исключений возвращаем структурированный ответ с `status`, `title`, кодом доменной ошибки и `traceId`. Чётко различаем `401` (неизвестно кто) и `403` (известно кто, но нет прав на этот ресурс), `409 Conflict` для конфликта версий и `422` для нарушения бизнес-правил. Для неидемпотентных мутаций (`POST /checkout`) требуем `Idempotency-Key`».
>
> **4. EF Core и производительность (~1.5 мин).**
> «В EF Core ключевой механизм — **Change Tracker**: он хранит снимки загруженных сущностей, чтобы при `SaveChangesAsync()` сформировать точечный `UPDATE` только по изменённым колонкам в одной транзакции. Для запросов записи это удобно, но на чистом чтении трекер тратит лишние RAM и CPU, поэтому на чтении мы используем `AsNoTracking()` или сразу проецируем данные в DTO через `Select(...)`, а для тяжёлых отчётов и пакетных выборок переходим на Dapper. При загрузке нескольких дочерних коллекций через `Include()` следим за Cartesian Explosion и включаем `AsSplitQuery()` (разделённый SQL-запрос в EF Core — устраняет Cartesian Explosion при нескольких Include, отправляя 2–3 отдельных SELECT). Миграции никогда не запускаем прямо из API-подов при масштабировании — их применяет отдельный `Migrator`-хост до выкатки новых реплик, чтобы не было гонки DDL между подами».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `ValidateOnBuild` / DI | «Чем `IOptions<T>`, `IOptionsSnapshot<T>` и `IOptionsMonitor<T>` отличаются?» | `IOptions` — Singleton, читается один раз на старте; `IOptionsSnapshot` — Scoped, перечитывает конфиг на каждый запрос; `IOptionsMonitor` — Singleton с `CurrentValue` и подпиской `OnChange` (подходит для `BackgroundService`). |
| `ForwardedHeaders` → `RateLimiter` | «Как защититься от подделки `X-Forwarded-For`?» | Очистить дефолты и явно прописать `KnownNetworks` (подсеть Ingress) + `ForwardLimit = 1`. Подробнее → `security-keycloak-token-exchange-middleware.md`. |
| `SaveChangesAsync` / трекинг | «Что такое `DbUpdateConcurrencyException` и как его настроить?» | Оптимистическая блокировка через `.IsRowVersion()` (`xmin` в PG, `rowversion` в MS SQL) или `.IsConcurrencyToken()` на явной колонке `version`. Подробнее → `saga-checkout-optimistic-concurrency.md`. |
| `AsSplitQuery` | «Какой компромисс у `AsSplitQuery()`?» | Вместо одного гигантского `JOIN` база выполняет несколько отдельных `SELECT`; между ними под `Read Committed` данные могут успеть измениться (нужна транзакция `Repeatable Read`, если критична абсолютная согласованность снимка). |
| Миграции EF Core | «Как переименовать или удалить колонку без даунтайма?» | Паттерн **Expand & Contract** в 2–3 релиза через отдельный `PreSync` Migrator Job. Подробнее → `ddd-grpc-redis-testing-cicd.md`. |
