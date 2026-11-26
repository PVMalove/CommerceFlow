# ProductsFlow.Observability.Core — OpenTelemetry & Graceful Shutdown для Worker/Job-хостов

Чистая платформенная библиотека наблюдаемости (`Microsoft.NET.Sdk`, **без зависимости от `Microsoft.AspNetCore.App`**) для всех фоновых воркеров и K8s Job-хостов платформы ProductsFlow (`Catalog`, `Order`, `Inventory`, `Identity`; перенос `Payment` и `Support` на паузе).

> Для веб-хостов ASP.NET Core (`dotnet/aspnet:10.0`) используйте надстройку [`ProductsFlow.Observability`](../ProductsFlow.Observability/README.md), которая дополняет эту библиотеку ASP.NET Core инструментацией, фильтром `/health/*` и `/metrics`, Prometheus scrape и zero-alloc `RequestContextMiddleware`.

---

## 1. Почему наблюдаемость разделена на `Observability.Core` и `Observability`

| Образ контейнера | Хосты | Фреймворк | Библиотека |
| --- | --- | --- | --- |
| `mcr.microsoft.com/dotnet/runtime:10.0` | `Migrator`, `OutboxWorker`, `OwnerWorker`, `SearchWorker`, `ReadModelWorker`, `SagaWorker`, `KeycloakWorker` | Только .NET Runtime (без ASP.NET Core) | **`ProductsFlow.Observability.Core`** |
| `mcr.microsoft.com/dotnet/aspnet:10.0` | `Host.Api` (`Catalog`, `Order`, `Inventory`, `Identity`) | .NET Runtime + `Microsoft.AspNetCore.App` | **`ProductsFlow.Observability`** |

Если бы чистый воркер ссылался на `ProductsFlow.Observability` (в котором есть `<FrameworkReference Include="Microsoft.AspNetCore.App" />`), его контейнер на образе `dotnet/runtime:10.0` упал бы при старте с ошибкой отсутствия shared framework `Microsoft.AspNetCore.App`. Разделение удерживает образы воркеров минимальными и защищено автоматическими архитектурными тестами во всех 4 перенесённых сервисах (`CatalogArchitectureTests`, `OrderArchitectureTests`, `InventoryArchitectureTests`, `IdentityArchitectureTests`).

---

## 2. Что настраивает `AddProductsFlowObservability(...)` (`Inject.cs`)

```csharp
builder.Services.AddProductsFlowObservability(
    builder.Configuration,
    serviceName: "catalog-readmodel-worker",
    meterNames: ["ProductsFlow.Catalog.Application"],
    activitySourceNames: ["ProductsFlow.Messaging.RabbitMq", "ProductsFlow.Messaging.RabbitMq.Events"]);
```

1. **OpenTelemetry Resource:** задаёт `service.name`, `service.version` и `service.instance.id` (`Environment.MachineName` = имя пода Kubernetes).
2. **Traces (`WithTracing`):**
   - `HttpClientInstrumentation` (`RecordException = true`);
   - подписка на переданные пользовательские `ActivitySource` (например, `ProductsFlow.Messaging.RabbitMq.Events` для сквозной трассировки `HTTP → Outbox → RabbitMQ → Worker`);
   - опциональное расширение `configureTracing` (используется веб-надстройкой).
3. **Metrics (`WithMetrics`):**
   - `RuntimeInstrumentation` (GC Gen0/1/2/LOH, размер кучи, ThreadPool queue length, contention, CPU);
   - `HttpClientInstrumentation` (длительности и коды исходящих HTTP-вызовов);
   - подписка на переданные `System.Diagnostics.Metrics.Meter`;
   - настраиваемый `MetricExportIntervalMilliseconds` (по умолчанию `15000` мс).
4. **Structured Logs (`AddOpenTelemetry`):**
   - включается **только при заданном OTLP-адресе** (`IncludeFormattedMessage = true`, `IncludeScopes = true`, `ParseStateValues = true`).
5. **Условный OTLP gRPC экспорт (`ResolveOtlpEndpoint`):**
   - читает `Observability:OtlpEndpoint` или стандартную переменную среды `OTEL_EXPORTER_OTLP_ENDPOINT`;
   - если адрес **не задан** — OTLP-экспортёры **не регистрируются**, поэтому локальный запуск и unit-тесты работают мгновенно и без спама сетевых ошибок подключения к `localhost:4317`.
6. **Согласованный Graceful Shutdown (`HostOptions.ShutdownTimeout`):**
   - выставляет `HostOptions.ShutdownTimeout = TimeSpan.FromSeconds(options.ShutdownTimeoutSeconds)` (по умолчанию **20 с**) в связке с Kubernetes `preStop: sleep 5` и `terminationGracePeriodSeconds: 30` (`5 + 20 + 5 буфер = 30`).

---

## 3. Конфигурация (`ProductsFlowObservabilityOptions`, секция `Observability`)

| Параметр / Env | По умолчанию | Назначение |
| --- | --- | --- |
| `Observability__OtlpEndpoint` или `OTEL_EXPORTER_OTLP_ENDPOINT` | `null` (отключено) | Абсолютный URI OpenTelemetry Collector (OTLP gRPC, например `http://otel-collector:4317`) |
| `Observability__ServiceVersion` | `"1.0.0"` | Атрибут `service.version` в OTel Resource |
| `Observability__PrometheusEnabled` | `true` | Используется веб-надстройкой для включения `GET /metrics` |
| `Observability__ShutdownTimeoutSeconds` | `20` (`[Range(1, 120)]`) | Таймаут `HostOptions.ShutdownTimeout` при получении `SIGTERM` |
| `Observability__MetricExportIntervalMilliseconds` | `15000` (`[Range(1000, 300000)]`) | Период отправки батчей метрик по OTLP |

---

## 4. Под капотом .NET: нулевая цена и правило кардинальности

- **Нулевая цена без слушателя:** в `Domain`, `Application` и `Infrastructure` используются только встроенные BCL-примитивы `System.Diagnostics.Metrics.Meter` и `System.Diagnostics.ActivitySource` (0 зависимостей от пакетов OpenTelemetry). Без подключённого `TracerProvider` вызов `ActivitySource.StartActivity(...)` возвращает `null` за ~2 нс без аллокаций.
- **Строго низкая кардинальность в `Meter`:** теги метрик допускают только конечные малые домены (`handler`, `kind`, `outcome`, `error_type`). Уникальные ID (`product_id`, `user_id`, `request_id`) передаются **только** в `Activity.SetTag` и структурированные логи — иначе Prometheus/TSDB получит взрыв кардинальности и OOM.
