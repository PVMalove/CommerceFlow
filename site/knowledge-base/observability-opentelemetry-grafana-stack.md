# Сквозная наблюдаемость (стек Grafana): OpenTelemetry, W3C `traceparent`, Loki, Tempo и Prometheus

Конспект на стыке SRE/Resilience и Observability: как связать срабатывания Circuit Breaker со сквозным трейсингом, пробросить W3C `traceparent` (стандартный заголовок W3C для сквозного трейсинга — связывает HTTP, gRPC, SQL, RabbitMQ и Kafka в одно дерево в Tempo/Grafana) через OpenTelemetry в структурированные логи Grafana Loki, настроить переход в Grafana Tempo и защитить Prometheus от взрыва кардинальности (Cardinality Explosion).

## 1. Суть: три столпа наблюдаемости

При срабатывании Circuit Breaker (`Open` / `503 Service Unavailable`) событие фиксируется в спане OpenTelemetry, а стандартный заголовок **W3C `traceparent`** автоматически обогащает структурированные логи в **Grafana Loki**, обеспечивая переход «лог ↔ трейс» в один клик (**Grafana Tempo**). При этом в метриках **Prometheus** хранятся только низкокардинальные лейблы (`target_service`, `state`, `reason`), а динамические идентификаторы (`deal_id` (идентификатор сделки/брони — явное имя сущности перед Id предотвращает перепутывание двух Guid-параметров местами), `user_id`, `trace_id`, `vin`) уходят строго в логи и трейсы.

## 2. W3C Trace Context и проброс `traceparent` в .NET

Спецификация **W3C Trace Context** задаёт формат заголовка:

```text
traceparent: 00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01
             │  │                                │                └─ TraceFlags (01 = sampled)
             │  │                                └─ ParentId / SpanId (16 hex)
             │  └─ TraceId (32 hex, сквозной ID всего распределённого запроса)
             └─ Версия протокола (00)
```

В .NET за это отвечает связка `System.Diagnostics.Activity` и OpenTelemetry instrumentation (`AddHttpClientInstrumentation()`): заголовок `traceparent` автоматически инжектируется в исходящие HTTP/gRPC-запросы и заголовки сообщений RabbitMQ/Kafka, объединяя сервисы в единое дерево спанов.

## 3. Связка Polly v8 Circuit Breaker с OpenTelemetry и Grafana Loki

```csharp
var pipeline = new ResiliencePipelineBuilder<HttpResponseMessage>()
    .AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
    {
        OnOpened = args =>
        {
            var activity = Activity.Current;
            // 1. Обогащаем текущий спан в OpenTelemetry
            activity?.AddEvent(new ActivityEvent("circuit_breaker_opened"));
            activity?.SetTag("resilience.circuit_breaker.state", "open");
            activity?.SetStatus(ActivityStatusCode.Error, "Dependency unavailable: Circuit breaker opened");

            // 2. Структурированный лог для Grafana Loki (TraceId и SpanId добавляет Enricher)
            Log.Error(
                "Circuit breaker открылся для сервиса {TargetService}. Причина: {FailureReason}",
                "CatalogPricingService",
                args.Outcome.Exception?.Message ?? args.Outcome.Result?.StatusCode.ToString());

            return default;
        }
    })
    .Build();
```

### Derived Fields в Grafana Loki → Tempo

Структурированный JSON-лог в Loki:

```json
{
  "timestamp": "2026-12-02T10:15:30Z",
  "level": "Error",
  "message": "Circuit breaker открылся для сервиса CatalogPricingService",
  "trace_id": "4bf92f3577b34da6a3ce929d0e0e4736",
  "span_id": "00f067aa0ba902b7",
  "target_service": "CatalogPricingService"
}
```

В Data Source **Loki** настраивается правило **Derived Fields** по регулярному выражению `"trace_id":"(?<trace_id>[a-f0-9]+)"` — Grafana превращает `trace_id` в кнопку прямого перехода в **Grafana Tempo** на диаграмму конкретного трейса. В самом Loki индексируются только потоковые метки (`app="deal-service"`, `env="prod"`), а JSON-тело парсится на лету (`| json`), защищая индекс от раздувания.

## 4. Защита Prometheus от Cardinality Explosion

В Prometheus TSDB каждая уникальная комбинация `metric_name{label1="v1", label2="v2"}` создаёт отдельный временной ряд (time series) в RAM и на диске. Помещение в метки `deal_id`, `vin`, `user_id` или `trace_id` на миллионе запросов создаёт миллион рядов и валит Prometheus по **OOM**.

| Хранилище | Допустимая кардинальность | Что туда писать |
| --- | --- | --- |
| **Prometheus (Метрики)** | **Строго низкая** (десятки–сотни комбинаций) | RED/USE метрики, `target_service`, `state`, `reason`, `route_template`, класс статуса (`2xx`/`4xx`/`5xx`). |
| **Loki (Логи) & Tempo (Трейсы)** | **Высокая** (миллионы уникальных значений) | `trace_id`, `span_id`, `deal_id`, `user_id`, `vin`, payload, стек исключения. |

Корректный пример метрик Circuit Breaker в Prometheus:

```promql
# Число рядов = сервисы × состояния (<= 20–30 рядов)
resilience_circuit_breaker_state{target_service="CatalogPricingService", state="open"} 1

# Число рядов ограничено фиксированным списком причин
resilience_circuit_breaker_events_total{target_service="CatalogPricingService", event="trip", reason="5xx"} 42
```

## 5. Кейс расследования инцидента в лизинговой ERP

1. Внешний шлюз поставщика начал отдавать `504 Gateway Timeout`.
2. В Prometheus сработал алерт `resilience_circuit_breaker_state{target_service="SupplierApi", state="open"} == 1`.
3. Дежурный на дашборде Grafana увидел всплеск fail-fast ответов `503` на нашем шлюзе, открыл панель Loki с логом `Circuit breaker открылся` и по `trace_id` перешёл в Tempo.
4. На водопаде трейса сразу стало видно: наши сервисы отработали за 3 мс, а спан `SupplierApi.GetQuoteAsync` висел ровно 2000 мс (внутренний таймаут), после чего выключатель изолировал поставщика и спас ThreadPool.

## 6. Компромиссы и отказ узла

- **Сэмплирование трейсов (Tail-based Sampling):** на 10 000+ RPS сохранять 100% трейсов слишком дорого. Быстрые успешные запросы сохраняют с вероятностью 1%, а все запросы с `ActivityStatusCode.Error`, высоким p99 или срабатыванием Circuit Breaker — со **100%** вероятностью.
- **Асинхронный `BatchActivityExportProcessor`:** при внезапном `OOMKilled` (убит ядром Linux за превышение лимита RAM (код 137) — при этом graceful shutdown и finally НЕ успевают выполниться) / `SIGKILL` последние буферизованные спаны могут не успеть уйти в коллектор — критичные ошибки обязательно дублируются в `ILogger`.
- **Микроаллокации контекста:** используйте переиспользуемый `ActivitySource` и избегайте тяжёлых вычислений в тегах, если `!activity.IsAllDataRequested`.

## 7. Как это выглядит в данных мониторинга (пример корреляции одного инцидента)

Связка трёх сигналов по одному сбою `SupplierApi` для сделки `LS-2026-0412`:

| Столп / Хранилище | Запись / Метрика | Низкая vs высокая кардинальность | Ключевые поля |
| --- | --- | --- | --- |
| **Prometheus** (TSDB) | `resilience_circuit_breaker_state` | Низкая (только сервис и статус) | `target_service="SupplierApi"`, `state="open"` → `1` |
| **Loki** (JSON-лог) | `Circuit breaker открылся` | Высокая (индексируется только `app/env`) | `trace_id="4bf92f…"`, `deal_no="LS-2026-0412"`, `reason="504"` |
| **Tempo** (Span) | `SupplierApi.GetQuoteAsync` | Высокая (дерево вызовов по `traceparent`) | `trace_id="4bf92f…"`, `duration_ms=2001`, `status="Error"` |

## 8. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Observability/Inject.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Inject.cs) — централизованная настройка OpenTelemetry (метрики, трейсинг, экспорт OTLP) и логирования для всех сервисов.
- [`backend/libs/ProductsFlow.Observability/Middleware/RequestContextMiddleware.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Middleware/RequestContextMiddleware.cs) — проброс корреляции (`trace_id` / `correlation_id`) в скоупы логов и заголовки ответа.
- [`backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Decorators/MetricsCommandHandlerDecorator.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Decorators/MetricsCommandHandlerDecorator.cs) — декоратор сбора RED-метрик и гистограмм времени выполнения команд без дублирования кода в хендлерах.
- [`backend/libs/ProductsFlow.Messaging.Kafka/Diagnostics/KafkaDiagnostics.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Messaging.Kafka/Diagnostics/KafkaDiagnostics.cs) — инжекция и извлечение W3C `traceparent` в заголовках сообщений Kafka.
- [`backend/observability/grafana/productsflow-highload-slo-dashboard.json`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/observability/grafana/productsflow-highload-slo-dashboard.json) — готовый дашборд Grafana со SLO, перцентилями latency и состоянием защитных барьеров.

## 9. Развёрнутый рассказ для интервью (~5 минут)

> **1. Три столпа Observability и зачем они связаны (~1 мин).**
> «Мониторинг — это ответ на вопрос «жив ли сервис», а **Observability** — способность понять *почему* система ведёт себя странно, не выкатывая новый релиз с дополнительными логами. Мы строим её на OpenTelemetry (`ProductsFlow.Observability/Inject.cs`) и стеке **Grafana**: **Prometheus** (метрики RED/USE — говорят, *что* сломалось и когда сработал алерт), **Loki** (структурированные JSON-логи — объясняют детали и бизнес-контекст) и **Tempo** (распределённые трейсы — показывают точный водопад вызовов между микросервисами, БД и брокерами)».
>
> **2. Prometheus и смертельный грех Cardinality Explosion (~1 мин).**
> «В Prometheus главная ошибка — класть в лейблы (tags) значения с высокой кардинальностью: `deal_id`, `user_id`, `vin`, `trace_id` или сырой URL с параметрами. Каждая уникальная комбинация лейблов создаёт новый временной ряд (time series) в памяти TSDB, и при росте трафика Prometheus падает по OOM. Поэтому в метриках (как в `MetricsCommandHandlerDecorator.cs` и дашборде `productsflow-highload-slo-dashboard.json`) мы используем строго ограниченные словари лейблов: `service`, `command_name`, `status`, `reason`, `target_service` — а все конкретные ID уходят в логи Loki и теги спанов Tempo».
>
> **3. Сквозной W3C `traceparent` через HTTP, gRPC, RabbitMQ и Kafka (~1 мин).**
> «Самая большая магия для скорости расследования — единый `trace_id` через всю цепочку. Для HTTP и gRPC OpenTelemetry пробрасывает заголовок W3C `traceparent` автоматически, а для асинхронных брокеров (RabbitMQ и Kafka, см. `KafkaDiagnostics.cs`) мы явно инжектим контекст `Activity.Current` в headers сообщения при записи в Outbox и извлекаем на стороне консьюмера. Тогда один клик по `trace_id` из лога Loki через **Derived Fields** открывает в Tempo всю картину от клика в BFF до коммита в PostgreSQL и шага MassTransit Saga».
>
> **4. Живой кейс расследования инцидента за 3 минуты (~1 мин).**
> «Как это работает в бою: когда внешний шлюз поставщика начал отдавать `504`, в Prometheus мгновенно загорелся алерт `resilience_circuit_breaker_state == 1`. Дежурный открыл дашборд, увидел всплеск fail-fast `503` без роста времени ответа наших БД, открыл лог перехода Circuit Breaker в Loki, кликнул по `trace_id` и в Tempo за секунду увидел: наши сервисы отработали за 3 мс, а спан `SupplierApi.GetQuoteAsync` упёрся в 2000 мс таймаута, после чего выключатель спас пул потоков».
>
> **5. Экономика трейсинга и надёжность экспорта (~1 мин).**
> «На высоком RPS хранить 100% трейсов слишком дорого, поэтому на уровне OpenTelemetry Collector настраиваем **Tail-based Sampling**: быстрые успешные запросы пишем с вероятностью 1–5%, а все ошибки, медленный хвост > p99 и срабатывания Circuit Breaker сохраняем со **100% вероятностью**. При этом критичные ошибки всегда дублируем в `ILogger`, чтобы при внезапном `OOMKill`/`SIGKILL` не потерять информацию из невыгруженного буфера `BatchActivityExportProcessor`».

## 10. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `Tail-based Sampling` | «Чем Tail-based Sampling сложнее Head-based в инфраструктуре OpenTelemetry Collector?» | Чтобы решить, оставлять ли трейс в конце, все спаны одного `trace_id` от всех подов должны прийти на *один и тот же* инстанс OTel Collector → нужен load-balancing exporter по `trace_id` и запас RAM под буфер активных трейсов. |
| `Histogram` vs `Summary` в Prometheus | «Почему для расчёта p95/p99 в кластере из 10 подов нельзя использовать `Summary`, а нужна `Histogram`?» | Перцентили нельзя усреднять между подами! `Histogram` отдаёт бакеты (`le`), которые честно суммируются по всем подам через `histogram_quantile(0.99, sum(rate(...)) by (le))` (или современные Native Histograms). |
| `RED` vs `USE` | «В чём разница между методологиями RED и USE?» | **RED** (Rate, Errors, Duration) — для сервисов и API (взгляд пользователя); **USE** (Utilization, Saturation, Errors) — для ресурсов железа/инфры (CPU, RAM, диск, пул БД, ThreadPool). |
| `Exemplars` | «Как перейти прямо с графика всплеска p99 в Prometheus сразу к конкретному трейсу в Tempo?» | Через **Prometheus Exemplars**: OpenTelemetry прикрепляет к сэмплу гистограммы конкретный `trace_id` медленного запроса, и Grafana рисует кликабельную точку прямо на графике! |
| `Loki` лейблы | «Почему в Loki тоже нельзя добавлять `trace_id` или `order_id` в индексные *labels*, хотя там хранятся логи?» | Loki индексирует только stream labels (как Prometheus): высококардинальные labels разобьют логи на миллионы микропотоков и убьют производительность. ID кладём в *JSON-тело* лога (Structured Metadata и JSON-парсер LogQL). |
