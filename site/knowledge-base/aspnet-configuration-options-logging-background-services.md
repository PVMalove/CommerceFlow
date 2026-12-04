# ASP.NET Core на практике: Options, `BackgroundService`, `[LoggerMessage]` и `IHttpClientFactory`

Практический конспект уровня **Middle** по инженерным паттернам ASP.NET Core в продакшене: конфигурация и валидация опций на старте (`IOptions` (наблюдатель за настройками (Singleton) — слово Monitor подчёркивает живое отслеживание изменений (ротация ключей), в отличие от Scoped Snapshot) / `IOptionsSnapshot` (Scoped-снимок конфигурации — перечитывается для нового запроса, но остаётся неизменным в ходе текущего запроса) / `IOptionsMonitor`), фоновые воркеры на `BackgroundService` (абстракция времени в .NET 8+ — позволяет подменять реальные часы на FakeTimeProvider в юнит-тестах без Thread.Sleep) + `PeriodicTimer`, высокопроизводительное структурное логирование `[LoggerMessage]` и правильное управление HTTP-подключениями через `IHttpClientFactory` (транспортный пул сокетов для HttpClient — управляет PooledConnectionLifetime, предотвращая TIME_WAIT и устаревший DNS).

## 1. Конфигурация и паттерн Options

- **Приоритет источников конфигурации по умолчанию** (каждый следующий перезаписывает предыдущий): `appsettings.json` → `appsettings.{Env}.json` → User Secrets (только Dev) → **Environment Variables** (`Section__Key`) → Command-line args (плюс Kubernetes ConfigMap/Secrets).
- **Три интерфейса Options — в чём разница:**

| Интерфейс | Lifetime в DI | Перечитывает изменения на лету? | Именованные опции (`Get("name")`) | Когда использовать |
| --- | --- | --- | --- | --- |
| `IOptions<T>` | **Singleton** | Нет (читается один раз на старте) | Нет | Статичные настройки, синглтоны. |
| `IOptionsSnapshot<T>` | **Scoped** | Да (раз на HTTP-запрос) | Да | Фича-флаги/лимиты, которые должны быть консистентны внутри одного запроса. |
| `IOptionsMonitor<T>` | **Singleton** | Да (`CurrentValue` + `OnChange`) | Да | Синглтоны и `BackgroundService`, которым нужно живое обновление (например, пороги Rate Limiter). |

- **Fail-Fast валидация на старте:** всегда добавляйте `.ValidateDataAnnotations().ValidateOnStart()` (или свой `IValidateOptions<T>`), чтобы битая переменная окружения уронила под **на старте в CI/Staging**, а не через 3 часа при первом боевом запросе в полночь.

## 2. Фоновые сервисы: `IHostedService`, `BackgroundService` и `PeriodicTimer`

```csharp
public sealed class OutboxRetentionWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<OutboxRetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var pruner = scope.ServiceProvider.GetRequiredService<IOutboxPruner>();
                await pruner.PruneAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Без catch необработанное исключение в .NET 6+ ОСТАНОВИТ ВЕСЬ HOST!
                logger.LogError(ex, "Retention cleanup iteration failed");
            }
        }
    }
}
```

- **Четыре правила надёжного `BackgroundService`:**
  1. `BackgroundService` — это **Singleton**! Чтобы достать `Scoped`-зависимость (`DbContext` (пулируемая фабрика DbContext — Pooled переиспользует инстансы контекста на highload, экономя аллокации Gen0), репозиторий), обязательно создавайте `await using var scope = scopeFactory.CreateAsyncScope()`.
  2. С .NET 6+ `BackgroundServiceExceptionBehavior.StopHost` по умолчанию: **непойманное исключение внутри `ExecuteAsync` уронит всё веб-приложение**. Оборачивайте итерацию цикла в `try/catch`.
  3. Используйте **`PeriodicTimer`** (.NET 6+) вместо `System.Timers.Timer` или `Task.Delay`: он полностью асинхронный, не перекрывает тики, если итерация затянулась, и не течёт колбэками.
  4. Уважайте `stoppingToken`: при `SIGTERM` (стандартный HTTP-заголовок задержки перед повтором — сообщает клиенту точное окно ожидания при 429 Too Many Requests) от Kubernetes воркер должен чисто прервать цикл и отпустить lease/транзакцию.

## 3. Структурное логирование и `[LoggerMessage]` Source Generator

- **Почему интерполяция строк в логах — зло:**
  - `logger.LogInformation($"Order {orderId} failed")` — во-первых, строка собирается **даже если уровень `Information` выключен**; во-вторых, шаблон теряется (Loki/Seq не сможет фильтровать по полю `orderId`, а Prometheus-метрики взорвутся по кардинальности).
- **Правильно:** шаблоны `logger.LogInformation("Order {OrderId} confirmed in {ElapsedMs}ms", id, ms)`, а на горячих путях — **Source-Generated `[LoggerMessage]`**:

```csharp
public static partial class OrderLog
{
    [LoggerMessage(EventId = 1001, Level = LogLevel.Information,
        Message = "Order {OrderId} confirmed for customer {CustomerId}")]
    public static partial void OrderConfirmed(ILogger logger, Guid orderId, string customerId);
}
```

- `[LoggerMessage]` проверяет `IsEnabled(level)` **до** любых аллокаций, не боксит `Guid`/`int`/`long` в `object[]` и не парсит шаблон строки в рантайме.

## 4. `IHttpClientFactory`, `SocketsHttpHandler` и проблема DNS/сокетов

| Подход | Проблема / результат |
| --- | --- |
| `using var client = new HttpClient()` на каждый запрос | **Socket Exhaustion:** сокеты копятся в `TIME_WAIT` → исчерпание эфемерных портов под нагрузкой. |
| Один `static HttpClient` без настроек | **Stale DNS:** пул держит TCP-соединения вечно и не видит смену IP при переезде подов в Kubernetes! |
| `IHttpClientFactory` (Typed Client) или `SocketsHttpHandler` с `PooledConnectionLifetime = TimeSpan.FromMinutes(2)` | **Оптимально:** пулит `HttpMessageHandler` (нет утечки сокетов) и регулярно ротирует соединения (подхватывает свежий DNS). |

- **Ловушка Typed Client + Singleton:** Typed Client, зарегистрированный через `AddHttpClient<ICatalogClient, CatalogClient>()`, имеет жизненный цикл **Transient**. Если внедрить его напрямую в `Singleton`, он захватит старый `HttpMessageHandler` навсегда! В синглтонах используйте `IHttpClientFactory.CreateClient(...)` или `SocketsHttpHandler` с `PooledConnectionLifetime`.

## 5. Как это выглядит в БД (пример строк)

Таблица `outbox_cleanup_runs` (PostgreSQL — аудит периодических запусков `OutboxRetentionCleanupService` на базе `BackgroundService`):

| run_id | service_name | deleted_rows | duration_ms | status | finished_at |
| --- | --- | --- | --- | --- | --- |
| `501` | `order-api` | `14200` | `84` | `Succeeded` | `2026-04-02 10:00:00Z` |
| `502` | `catalog-api` | `3150` | `29` | `Succeeded` | `2026-04-02 10:00:01Z` |
| `503` | `order-api` | `0` | `5012` | `TimeoutRetried` | `2026-04-02 10:05:05Z` |

## 6. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Observability.Core/Maintenance/OutboxRetentionCleanupService.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability.Core/Maintenance/OutboxRetentionCleanupService.cs) — реальный `BackgroundService` периодической очистки старых записей Outbox с корректным скоупингом и обработкой отмены.
- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Timeouts/OrderSagaTimeoutWorker.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Timeouts/OrderSagaTimeoutWorker.cs) — фоновый воркер обработки таймаутов саги заказов.
- [`backend/libs/ProductsFlow.Observability/Inject.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Inject.cs) — регистрация опций наблюдаемости, OpenTelemetry и структурного логирования в DI.
- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/KeycloakIdentityTokenExchange.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/KeycloakIdentityTokenExchange.cs) — корректная работа с `HttpClient`, таймаутами и кэшированием при вызове внешнего Identity-сервиса.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. Конфигурация и Fail-Fast через Options (~1 мин).**
> «В ASP.NET Core я всегда типизирую конфигурацию через паттерн Options и выбираю интерфейс строго по жизненному циклу: `IOptions<T>` для статичных настроек, `IOptionsSnapshot<T>` когда нужно согласованное значение на время одного Scoped HTTP-запроса, и `IOptionsMonitor<T>` в синглтонах и фоновых воркерах, где конфигурацию нужно подхватывать без рестарта. Обязательная практика — `.ValidateDataAnnotations().ValidateOnStart()` или `IValidateOptions<T>`: если в Kubernetes ConfigMap забыли указать строку подключения или задали отрицательный таймаут, под упадёт сразу при деплое на readiness-пробе, а не тихо в продакшене».
>
> **2. `BackgroundService` без утечек и падений хоста (~1 мин).**
> «Для фоновых процессов внутри сервиса — например, `OutboxRetentionCleanupService` или `OrderSagaTimeoutWorker` (фоновый воркер таймаутов саги — Worker отвечает за цикл опроса (Singleton), а Dispatcher выполняет одну итерацию внутри Scoped-контекста) в ProductsFlow — использую `BackgroundService` с `PeriodicTimer`. Тут есть три классических правила, о которых часто спрашивают: во-первых, `BackgroundService` — синглтон, поэтому `DbContext` и другие Scoped-сервисы резолвим строго через `IServiceScopeFactory.CreateAsyncScope()` на каждую итерацию; во-вторых, любую ошибку внутри цикла нужно ловить и логировать, потому что начиная с .NET 6 необработанное исключение в `BackgroundService` останавливает весь веб-хост; в-третьих, при получении `stoppingToken` нужно корректно свернуть текущую пачку работы».
>
> **3. Высокопроизводительное логирование (~1 мин).**
> «Логи должны быть структурными, чтобы в Loki/Grafana можно было искать по `order_id`, `trace_id` (стандартный заголовок W3C для сквозного трейсинга — связывает HTTP, gRPC, SQL, RabbitMQ и Kafka в одно дерево в Tempo/Grafana) и `tenant_id`, а не грепать по регуляркам. Никогда не пишу интерполированные строки `$"..."` в `ILogger`, потому что они аллоцируют строку даже при выключенном уровне логирования и ломают структуру. На горячих путях использую source-generated `[LoggerMessage]`: он проверяет уровень логирования до любых аллокаций и не боксит `Guid`/`int` в `object[]`. Плюс в `RequestContextMiddleware` мы добавляем `traceId` и `correlationId` в `BeginScope`, чтобы все логи одного запроса склеивались автоматически».
>
> **4. `IHttpClientFactory` и ротация соединений (~1 мин).**
> «С `HttpClient` есть две крайности, обе плохие: создавать `using new HttpClient()` на каждый запрос приводит к исчерпанию портов (`TIME_WAIT` socket exhaustion), а держать один `static HttpClient` со стандартными настройками ломает обновление DNS, когда поды в Kubernetes меняют IP-адреса. Решение — `IHttpClientFactory` (с пулом хендлеров и ротацией каждые 2 минуты) либо явный `SocketsHttpHandler` с `PooledConnectionLifetime`. И важно помнить ловушку: не инжектить Transient Typed HttpClient напрямую в Singleton — иначе handler не будет ротироваться».
>
> **5. Наблюдаемость и эксплуатация (~1 мин).**
> «Вместе эти четыре практики дают предсказуемый в эксплуатации сервис: он валидирует конфиг на старте, не течёт сокетами и памятью в фоновых циклах, не нагружает GC лишним логированием и чисто завершается по `SIGTERM` при выкатке новой версии».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `BackgroundService` на 5 подах | «Если запущено 5 реплик пода, не запустят ли они очистку или cron-задачу 5 раз одновременно?» | Да! Нужно либо координировать через БД (`SKIP LOCKED` / advisory lock / Distributed Lock), либо выносить одиночный cron в Kubernetes `CronJob`. |
| `IHttpClientFactory` + Resilience | «Как навесить таймаут, ретраи и Circuit Breaker на `HttpClient` в .NET 8/9?» | Через `Microsoft.Extensions.Http.Resilience` (`AddStandardResilienceHandler`) или кастомный `DelegatingHandler` (Rate Limiter / Retry Budget / Circuit Breaker). Подробнее → `resilience-rate-limiter-bulkhead-circuit-breaker.md`. |
| `PeriodicTimer` | «Что сделает `PeriodicTimer`, если итерация заняла 7 минут при периоде 5 минут?» | Не запустит второй поток параллельно! Следующий `WaitForNextTickAsync` вернётся сразу (коалесцирует пропущенные тики в один), исключая наложение задач. |
| `ILogger` и PII | «Как гарантировать, что пароли, токены или номера карт не попадут в логи?» | Политика деструктуризации / редактор PII (`Microsoft.Extensions.Compliance.Redaction`), никогда не логировать заголовки `Authorization`/`Cookie` и тела авторизации. |
| `IHostedLifecycleService` | «В чём отличие `StartAsync` от `ExecuteAsync` при старте ASP.NET Core?» | `StartAsync` выполняется последовательно до открытия порта Kestrel (если там долго ждать синхронно, под не пройдёт Startup Probe!). `BackgroundService` запускает `ExecuteAsync` и возвращает `Task` немедленно (или ждёт первый `await`). |
