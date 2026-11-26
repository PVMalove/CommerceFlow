# ProductsFlow.Observability — Веб-наблюдаемость для ASP.NET Core хостов

Надстройка над [`ProductsFlow.Observability.Core`](../ProductsFlow.Observability.Core/README.md) для веб-хостов ASP.NET Core (`mcr.microsoft.com/dotnet/aspnet:10.0`): `Catalog.Host.Api`, `Order.Host.Api`, `Inventory.Host.Api`, `Identity.Host.Api` (и последующих API-хостов).

---

## 1. Подключение в `Host.Api` (`Inject.cs`)

```csharp
// Регистрация сервисов (в Inject.cs)
services.AddProductsFlowWebObservability(
    configuration,
    serviceName: "catalog-api",
    meterNames:
    [
        "ProductsFlow.Catalog.Application",
        "ProductsFlow.Catalog.Search",
        "ProductsFlow.Catalog.IdentityClient"
    ],
    activitySourceNames:
    [
        "ProductsFlow.Messaging.RabbitMq",
        "ProductsFlow.Messaging.RabbitMq.Events"
    ]);

// Конвейер middleware и маршрутов (в Program.cs / Inject.cs)
app.UseMiddleware<RequestContextMiddleware>();
app.MapProductsFlowMetrics(); // GET /metrics (только внутри кластера, НЕ публиковать в Ingress!)
```

### Что добавляет веб-слой поверх `Observability.Core`
1. **ASP.NET Core Tracing с шумоподавлением (`AddAspNetCoreInstrumentation`):**
   - `RecordException = true`;
   - `Filter = static httpContext => !IsInfrastructureNoisePath(httpContext.Request.Path)` — исключает частые зонды Kubernetes (`/health/live`, `/health/ready`) и scrape Prometheus (`/metrics`) из распределённой трассировки, экономя хранилище Tempo/Jaeger и CPU.
2. **ASP.NET Core Metrics + гибридный экспорт (OTLP gRPC + Prometheus `/metrics`):**
   - `AddAspNetCoreInstrumentation()` (гистограммы длительностей HTTP/gRPC, активные запросы, коды ответов);
   - если `Observability:PrometheusEnabled == true` (по умолчанию `true`), подключается `AddPrometheusExporter()`, а `app.MapProductsFlowMetrics()` регистрирует анонимный маршрут `GET /metrics`;
   - при заданном `OTEL_EXPORTER_OTLP_ENDPOINT` параллельно работает push-экспорт Traces + Metrics + Logs по OTLP gRPC.
3. **Безопасность `/metrics`:**
   - `/metrics` **никогда не публикуется** во внешнем Kubernetes `Ingress` (в `Ingress` открыты только бизнес-префиксы `/api/v1/products` и `/api/v1/catalog`);
   - внутри кластера Prometheus собирает `/metrics` на порту `8080` по аннотациям `prometheus.io/scrape: "true"`, а `NetworkPolicy` ограничивает доступ к порту только пространством имён `monitoring` и ingress-контроллером.

---

## 2. Zero-Alloc `RequestContextMiddleware` и `RequestContextLog`

`Middleware/RequestContextMiddleware.cs` и `Middleware/RequestContextLog.cs` отвечают за корреляцию каждого HTTP-запроса:

- **Корреляция `X-Request-ID` + W3C `trace_id`/`span_id`:**
  - принимает входящий `X-Request-ID` либо генерирует `Guid.NewGuid().ToString("D")`;
  - проверяет длину (`<= 128`) и отсутствие управляющих символов (`char.IsControl` по `ReadOnlySpan<char>`) — защита от **Log Injection (CRLF)**;
  - записывает `http.request_id` в `Activity.Current` и пробрасывает `X-Request-ID` в ответ через `static`-лямбду `context.Response.OnStarting(static state => ..., (context.Response, requestId))` (0 замыканий и `DisplayClass`).
- **Защита от спуфинга логов:**
  - недоверенные заголовки `X-User-Id` / `X-User-Role` **не читаются и не логируются**;
  - `actor_id` попадает в лог только после верификации Bearer-токена через `ITokenVerifier` (если подключён), причём сама авторизация выполняется на уровне эндпоинта.
- **Минимизация аллокаций Gen 0:**
  - один компактный массив `KeyValuePair<string, object?>[4]` для `BeginScope` вместо двух `Dictionary<string, object?>` на каждый запрос;
  - измерение длительности через `Stopwatch.GetTimestamp()` / `Stopwatch.GetElapsedTime(started)` (0 аллокаций объекта `Stopwatch`);
  - структурированное логирование через Source Generator `[LoggerMessage]` в `RequestContextLog` (0 боксинга `int` и `double`);
  - пропуск шумового логирования на `/health/*` и `/metrics`.

---

## 3. Проверка в тестах

- `ProductsFlow.Domains.Tests` (`ObservabilityTests`) проверяет генерацию/валидацию `X-Request-ID`, верификацию субъекта через `ITokenVerifier` и защиту от сбоя верификатора.
- HTTP-тесты локального Kestrel (`CatalogStep5HostsTests`, `OrderHostApiHttpTests`, `InventoryHostApiHttpTests`, `IdentityHostApiHttpTests`) проверяют, что `GET /metrics` отдаёт `200 OK` с валидной Prometheus-экспозицией (`# TYPE ...`) и метриками CQRS-пайплайна.
