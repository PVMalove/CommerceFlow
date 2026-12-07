# ASP.NET Core на практике: Options, `BackgroundService`, `[LoggerMessage]` и `IHttpClientFactory`

Практический конспект уровня **Middle** по инженерным паттернам ASP.NET Core в продакшене. Разбираем типизированную конфигурацию и валидацию опций на старте (`IOptions`, `IOptionsSnapshot`, который перечитывает снимок на каждый Scoped-запрос, и `IOptionsMonitor`, который работает как Singleton-наблюдатель за живыми изменениями вроде ротации ключей), фоновые воркеры на `BackgroundService` (базовый класс ASP.NET Core для фоновых задач в жизненном цикле хоста) с `PeriodicTimer`, структурное логирование через `[LoggerMessage]` и управление HTTP-соединениями через `IHttpClientFactory` (транспортный пул сокетов для `HttpClient`, управляющий `PooledConnectionLifetime` против `TIME_WAIT` и устаревшего DNS).

## 1. Конфигурация и паттерн Options

По умолчанию ASP.NET Core загружает источники конфигурации в строгом порядке, где каждый следующий перезаписывает предыдущий: сначала `appsettings.json`, затем `appsettings.{Env}.json`, User Secrets (только в Development), переменные окружения (`Section__Key`) и аргументы командной строки. В Kubernetes поверх этого подключают ConfigMap и Secrets.

| Интерфейс | Lifetime в DI | Перечитывает изменения на лету? | Именованные опции (`Get("name")`) | Когда использовать |
| --- | --- | --- | --- | --- |
| `IOptions<T>` | `Singleton` | Нет (читается один раз на старте) | Нет | Статичные настройки и синглтоны. |
| `IOptionsSnapshot<T>` | `Scoped` | Да (раз на HTTP-запрос) | Да | Фича-флаги и лимиты, которые должны оставаться согласованными внутри одного запроса. |
| `IOptionsMonitor<T>` | `Singleton` | Да (`CurrentValue` и `OnChange`) | Да | Синглтоны и `BackgroundService`, которым нужно живое обновление (например, пороги Rate Limiter). |

Чтобы конфигурация работала по принципу Fail-Fast, добавляйте к регистрации опций `.ValidateDataAnnotations().ValidateOnStart()` или собственный `IValidateOptions<T>`. Тогда битая переменная окружения уронит под сразу на старте в CI или Staging, а не через три часа в полночь при первом боевом запросе.

## 2. Фоновые сервисы: `IHostedService`, `BackgroundService` и `PeriodicTimer`

```csharp
public sealed class OutboxRetentionWorker(
    // Принимаем IServiceScopeFactory, а не IOutboxPruner напрямую:
    // BackgroundService является Singleton, а очиститель обычно зависит от Scoped DbContext.
    IServiceScopeFactory scopeFactory,
    ILogger<OutboxRetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // PeriodicTimer (.NET 6+) полностью асинхронный и не запускает параллельные тики,
        // даже если предыдущая итерация заняла больше 5 минут.
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                // Открываем асинхронный scope на каждую итерацию, чтобы DbContext и соединения
                // освобождались сразу после прохода, а не копились до остановки хоста.
                await using var scope = scopeFactory.CreateAsyncScope();
                var pruner = scope.ServiceProvider.GetRequiredService<IOutboxPruner>();
                await pruner.PruneAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Штатная остановка по SIGTERM: спокойно выходим из цикла без ложной ошибки в логах.
                break;
            }
            catch (Exception ex)
            {
                // Начиная с .NET 6 необработанное исключение внутри ExecuteAsync останавливает весь IHost!
                logger.LogError(ex, "Retention cleanup iteration failed");
            }
        }
    }
}
```

Четыре правила надёжного `BackgroundService`:

1. `BackgroundService` работает как **Singleton**. Чтобы достать `Scoped`-зависимость (`DbContext` или репозиторий), открывайте `await using var scope` через `scopeFactory.CreateAsyncScope()` на каждую итерацию.
2. С .NET 6+ действует настройка по умолчанию `BackgroundServiceExceptionBehavior.StopHost`: непойманное исключение внутри `ExecuteAsync` остановит всё веб-приложение. Всегда оборачивайте тело цикла в `try/catch`.
3. Используйте **`PeriodicTimer`** (.NET 6+) вместо `System.Timers.Timer` и `Task.Delay`. Он асинхронный, не перекрывает тики при долгой итерации и не держит утекающих колбэков.
4. Передавайте `stoppingToken` во все асинхронные вызовы. Когда Kubernetes пришлёт `SIGTERM` (сигнал штатного завершения процесса), воркер чисто прервёт цикл и освободит аренду или транзакцию.

> **Главная ошибка:** внедрить `DbContext` напрямую в конструктор `BackgroundService` или оставить тело `ExecuteAsync` без `try/catch`. Первое создаёт Captive Dependency и приводит к падениям и утечке памяти, а второе при первом же сетевом сбое роняет весь ASP.NET Core хост целиком. Создавайте `CreateAsyncScope()` на каждый тик и перехватывайте исключения внутри цикла.

## 3. Структурное логирование и `[LoggerMessage]` Source Generator

Интерполяция строк в логах (`logger.LogInformation($"Order {orderId} failed")`) вредит сразу по двум причинам. Во-первых, .NET собирает строку в памяти, даже если уровень `Information` выключен. Во-вторых, шаблон теряется, поэтому Loki и Seq не могут фильтровать события по полю `orderId`, а метрики Prometheus раздуваются по кардинальности.

В обычном коде используйте шаблоны сообщений (`logger.LogInformation("Order {OrderId} confirmed in {ElapsedMs}ms", id, ms)`), а на горячих путях подключайте **Source-Generated `[LoggerMessage]`**:

```csharp
public static partial class OrderLog
{
    // Source Generator генерирует код на этапе компиляции:
    // заранее проверяет logger.IsEnabled(LogLevel.Information), избегает boxing для Guid/int
    // и не парсит шаблон строки в рантайме.
    [LoggerMessage(
        EventId = 1001,
        Level = LogLevel.Information,
        Message = "Order {OrderId} confirmed for customer {CustomerId}")]
    public static partial void OrderConfirmed(ILogger logger, Guid orderId, string customerId);
}
```

Атрибут `[LoggerMessage]` проверяет `IsEnabled(level)` до любых аллокаций, не упаковывает `Guid`, `int` и `long` в массив `object[]` и не парсит шаблон строки во время работы сервиса.

## 4. `IHttpClientFactory`, `SocketsHttpHandler` и проблема DNS и сокетов

| Подход | Проблема / результат |
| --- | --- |
| `using var client = new HttpClient()` на каждый запрос | **Socket Exhaustion:** сокеты копятся в `TIME_WAIT` и быстро исчерпывают эфемерные порты под нагрузкой. |
| Один `static HttpClient` без настроек | **Stale DNS:** пул держит TCP-соединения вечно и не видит смену IP-адресов при переезде подов в Kubernetes. |
| `IHttpClientFactory` (Typed Client) или `SocketsHttpHandler` с `PooledConnectionLifetime = TimeSpan.FromMinutes(2)` | **Оптимально:** пулит `HttpMessageHandler` без утечки сокетов и регулярно ротирует соединения, подхватывая свежий DNS. |

У типизированного клиента есть скрытая ловушка. Typed Client, зарегистрированный через `AddHttpClient` (например, `ICatalogClient` и `CatalogClient`), получает жизненный цикл **Transient**. Если внедрить его напрямую в `Singleton`, он захватит первый `HttpMessageHandler` навсегда. Внутри синглтонов вызывайте `IHttpClientFactory.CreateClient(...)` или настраивайте `SocketsHttpHandler` с явным `PooledConnectionLifetime`.

## 5. Как это выглядит в БД (пример строк)

Таблица `outbox_cleanup_runs` в PostgreSQL хранит аудит периодических запусков `OutboxRetentionCleanupService` на базе `BackgroundService`:

| run_id | service_name | deleted_rows | duration_ms | status | finished_at |
| --- | --- | --- | --- | --- | --- |
| `501` | `order-api` | `14200` | `84` | `Succeeded` | `2026-04-02 10:00:00Z` |
| `502` | `catalog-api` | `3150` | `29` | `Succeeded` | `2026-04-02 10:00:01Z` |
| `503` | `order-api` | `0` | `5012` | `TimeoutRetried` | `2026-04-02 10:05:05Z` |

## 6. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Observability.Core/Maintenance/OutboxRetentionCleanupService.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability.Core/Maintenance/OutboxRetentionCleanupService.cs): `BackgroundService` периодической очистки старых записей Outbox с корректным скоупингом и обработкой отмены.
- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Timeouts/OrderSagaTimeoutWorker.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Timeouts/OrderSagaTimeoutWorker.cs): фоновый воркер обработки таймаутов саги заказов.
- [`backend/libs/ProductsFlow.Observability/Inject.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Inject.cs): регистрация опций наблюдаемости, OpenTelemetry и структурного логирования в DI.
- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/KeycloakIdentityTokenExchange.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/KeycloakIdentityTokenExchange.cs): работа с `HttpClient`, таймаутами и кэшированием при вызове внешнего Identity-сервиса.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. Конфигурация и Fail-Fast через Options (~1 мин).**
> «В ASP.NET Core я типизирую конфигурацию через паттерн Options и выбираю интерфейс строго по жизненному циклу. Для статичных настроек беру `IOptions<T>`, для согласованного значения внутри одного Scoped HTTP-запроса использую `IOptionsSnapshot<T>`, а в синглтонах и фоновых воркерах подключаю `IOptionsMonitor<T>`, чтобы подхватывать изменения без рестарта. К каждой секции добавляю `.ValidateDataAnnotations().ValidateOnStart()` или `IValidateOptions<T>`. Если в Kubernetes ConfigMap забыли строку подключения или указали отрицательный таймаут, под упадёт сразу при деплое на readiness-пробе, а не тихо в продакшене».
>
> **2. `BackgroundService` без утечек и падений хоста (~1 мин).**
> «Для фоновых задач внутри сервиса, таких как `OutboxRetentionCleanupService` и `OrderSagaTimeoutWorker` (фоновый Singleton-воркер таймаутов саги, запускающий Scoped-диспетчер на каждую итерацию) в ProductsFlow, я беру `BackgroundService` с `PeriodicTimer`. Здесь действуют три правила. Во-первых, `BackgroundService` это синглтон, поэтому `DbContext` и другие Scoped-сервисы я резолвлю строго через `IServiceScopeFactory.CreateAsyncScope()` на каждый тик. Во-вторых, любую ошибку внутри цикла нужно перехватывать и логировать, потому что с .NET 6 необработанное исключение останавливает весь веб-хост. В-третьих, при срабатывании `stoppingToken` воркер должен корректно свернуть текущую пачку работы».
>
> **3. Высокопроизводительное логирование (~1 мин).**
> «Логи должны быть структурными, чтобы в Loki и Grafana искать по `order_id`, `trace_id` (стандартный идентификатор W3C для сквозного трейсинга, связывающий HTTP, gRPC, SQL, RabbitMQ и Kafka в одно дерево в Tempo и Grafana) и `tenant_id`, а не грепать регулярками. Я никогда не передаю интерполированные строки `$"..."` в `ILogger`, потому что они аллоцируют строку даже при выключенном уровне и ломают структуру. На горячих путях использую source-generated `[LoggerMessage]`: он проверяет уровень логирования до аллокаций и не боксит `Guid` и `int` в `object[]`. Дополнительно `RequestContextMiddleware` кладёт `traceId` и `correlationId` в `BeginScope`, склеивая все логи одного запроса».
>
> **4. `IHttpClientFactory` и ротация соединений (~1 мин).**
> «С `HttpClient` есть две опасные крайности. Создавать `new HttpClient()` в блоке `using` на каждый запрос ведёт к исчерпанию портов (`TIME_WAIT` socket exhaustion). Держать один `static HttpClient` со стандартными настройками ломает обновление DNS, когда поды в Kubernetes меняют IP-адреса. Решение даёт `IHttpClientFactory` с пулом хендлеров и ротацией каждые 2 минуты, либо явный `SocketsHttpHandler` с `PooledConnectionLifetime`. При этом нельзя инжектить Transient Typed `HttpClient` напрямую в Singleton, иначе handler перестанет ротироваться».
>
> **5. Наблюдаемость и эксплуатация (~1 мин).**
> «Эти четыре практики делают сервис предсказуемым в эксплуатации. Он проверяет конфиг при старте, не теряет сокеты и память в фоновых циклах, не нагружает GC лишними аллокациями на логах и чисто завершается по `SIGTERM` при выкатке новой версии».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `BackgroundService` на 5 подах | «Если запущено 5 реплик пода, не запустят ли они очистку или cron-задачу 5 раз одновременно?» | Да, запустят. Нужно координировать работу через БД (`SKIP LOCKED`, advisory lock или Distributed Lock) либо выносить одиночный cron в Kubernetes `CronJob`. |
| `IHttpClientFactory` + Resilience | «Как навесить таймаут, ретраи и Circuit Breaker на `HttpClient` в .NET 8/9?» | Через `Microsoft.Extensions.Http.Resilience` (`AddStandardResilienceHandler`) или кастомный `DelegatingHandler` (Rate Limiter, Retry Budget, Circuit Breaker). Подробнее см. `resilience-rate-limiter-bulkhead-circuit-breaker.md`. |
| `PeriodicTimer` | «Что сделает `PeriodicTimer`, если итерация заняла 7 минут при периоде 5 минут?» | Он не запустит второй поток параллельно. Следующий `WaitForNextTickAsync` вернётся сразу, склеив пропущенные тики в один и исключив наложение задач. |
| `ILogger` и PII | «Как гарантировать, что пароли, токены или номера карт не попадут в логи?» | Настроить политику деструктуризации и редактор PII (`Microsoft.Extensions.Compliance.Redaction`), а также никогда не логировать заголовки `Authorization`, `Cookie` и тела запросов авторизации. |
| `IHostedLifecycleService` | «В чём отличие `StartAsync` от `ExecuteAsync` при старте ASP.NET Core?» | `StartAsync` выполняется последовательно до открытия порта Kestrel. Если там долго ждать синхронно, под не пройдёт Startup Probe. `BackgroundService` запускает `ExecuteAsync` и возвращает `Task` немедленно (или до первого `await`). |
