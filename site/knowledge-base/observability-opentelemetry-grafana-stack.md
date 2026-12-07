# Сквозная наблюдаемость (стек Grafana): OpenTelemetry, W3C `traceparent`, Loki, Tempo и Prometheus

Конспект на стыке SRE, Resilience и Observability. Внутри разобраны связка срабатываний Circuit Breaker со сквозным трейсингом, проброс W3C `traceparent` (стандартный заголовок W3C для сквозного трейсинга: связывает HTTP, gRPC, SQL, RabbitMQ и Kafka в одно дерево в Tempo и Grafana) через OpenTelemetry в структурированные логи Grafana Loki, настройка перехода в Grafana Tempo и защита Prometheus от взрыва кардинальности (Cardinality Explosion).

## 1. Суть: три столпа наблюдаемости

При срабатывании Circuit Breaker (`Open`, `503 Service Unavailable`) сервис записывает событие в спан OpenTelemetry. Стандартный заголовок **W3C `traceparent`** автоматически обогащает структурированные логи в **Grafana Loki** и даёт переход между логом и трейсом в **Grafana Tempo** в один клик.

В метриках **Prometheus** хранятся только низкокардинальные лейблы (`target_service`, `state`, `reason`). Динамические идентификаторы (`deal_id`, идентификатор сделки или брони: явное имя сущности перед `Id` не даёт перепутать два `Guid`-параметра местами, `user_id`, `trace_id`, `vin`) уходят строго в логи и трейсы.

## 2. W3C Trace Context и проброс `traceparent` в .NET

Спецификация **W3C Trace Context** задаёт формат заголовка:

```text
traceparent: 00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01
             │  │                                │                └─ TraceFlags (01 = sampled)
             │  │                                └─ ParentId / SpanId (16 hex)
             │  └─ TraceId (32 hex, сквозной ID всего распределённого запроса)
             └─ Версия протокола (00)
```

В .NET за проброс контекста отвечает связка `System.Diagnostics.Activity` и OpenTelemetry instrumentation (`AddHttpClientInstrumentation()`). Инструментация автоматически добавляет заголовок `traceparent` в исходящие HTTP/gRPC-запросы и заголовки сообщений RabbitMQ и Kafka, объединяя вызовы сервисов в единое дерево спанов.

## 3. Связка Polly v8 Circuit Breaker с OpenTelemetry и Grafana Loki

```csharp
var pipeline = new ResiliencePipelineBuilder<HttpResponseMessage>()
    .AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
    {
        // Срабатывает в момент, когда доля ошибок превысила порог и выключатель разомкнул цепь
        OnOpened = args =>
        {
            // Берём текущий распределённый спан (Activity), привязанный к запросу через AsyncLocal
            var activity = Activity.Current;

            // 1. Фиксируем факт размыкания в спане OpenTelemetry для отображения на водопаде Tempo
            activity?.AddEvent(new ActivityEvent("circuit_breaker_opened"));
            activity?.SetTag("resilience.circuit_breaker.state", "open");
            // Помечаем спан как ошибочный, чтобы Tail-based Sampling сохранил этот трейс со 100% вероятностью
            activity?.SetStatus(ActivityStatusCode.Error, "Dependency unavailable: Circuit breaker opened");

            // 2. Пишем структурированный лог для Grafana Loki (Enricher автоматически добавит trace_id и span_id)
            Log.Error(
                "Circuit breaker открылся для сервиса {TargetService}. Причина: {FailureReason}",
                "CatalogPricingService",
                args.Outcome.Exception?.Message ?? args.Outcome.Result?.StatusCode.ToString());

            // Возвращаем завершённый ValueTask без лишних аллокаций
            return default;
        }
    })
    .Build();
```

### Derived Fields в Grafana Loki и переход в Tempo

Структурированный JSON-лог в Loki выглядит так:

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

В Data Source **Loki** настраивают правило **Derived Fields** по регулярному выражению `"trace_id":"(?<trace_id>[a-f0-9]+)"`. Grafana превращает `trace_id` в кнопку прямого перехода в **Grafana Tempo** на диаграмму конкретного трейса. Сам Loki индексирует только потоковые метки (`app="deal-service"`, `env="prod"`), а JSON-тело парсит на лету (`| json`), защищая индекс от раздувания.

## 4. Защита Prometheus от Cardinality Explosion

В Prometheus TSDB каждая уникальная комбинация `metric_name{label1="v1", label2="v2"}` создаёт отдельный временной ряд (time series) в RAM и на диске.

> **Главная ошибка:** добавлять высококардинальные идентификаторы (`deal_id`, `vin`, `user_id`, `trace_id` или сырой URL с параметрами) в лейблы метрик Prometheus или индексные labels Loki. На миллионе запросов Prometheus создаст миллион временных рядов и упадёт по **OOM**, а Loki разобьёт логи на миллионы микропотоков. Используйте в метриках только фиксированный словарь лейблов (`target_service`, `state`, `reason`, `route_template`), а все уникальные ID пишите в JSON-тело лога и теги спанов.

| Хранилище | Допустимая кардинальность | Что туда писать |
| --- | --- | --- |
| **Prometheus (Метрики)** | **Строго низкая** (десятки или сотни комбинаций) | RED/USE метрики, `target_service`, `state`, `reason`, `route_template`, класс статуса (`2xx`, `4xx`, `5xx`). |
| **Loki (Логи) и Tempo (Трейсы)** | **Высокая** (миллионы уникальных значений) | `trace_id`, `span_id`, `deal_id`, `user_id`, `vin`, payload, стек исключения. |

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
4. На водопаде трейса сразу стало видно, что наши сервисы отработали за 3 мс, а спан `SupplierApi.GetQuoteAsync` висел ровно 2000 мс (внутренний таймаут), после чего выключатель изолировал поставщика и спас ThreadPool.

## 6. Компромиссы и отказ узла

- **Сэмплирование трейсов (Tail-based Sampling):** при нагрузке 10 000+ RPS сохранять 100% трейсов слишком дорого. Быстрые успешные запросы сохраняют с вероятностью 1%, а все запросы с `ActivityStatusCode.Error`, высоким p99 или срабатыванием Circuit Breaker записывают со **100%** вероятностью.
- **Асинхронный `BatchActivityExportProcessor`:** при внезапном `OOMKilled` (убит ядром Linux за превышение лимита RAM с кодом 137: `graceful shutdown` и `finally` не успевают выполниться) или `SIGKILL` последние буферизованные спаны могут не успеть уйти в коллектор. Поэтому критичные ошибки обязательно дублируют в `ILogger`.
- **Микроаллокации контекста:** используйте переиспользуемый `ActivitySource` и не выполняйте тяжёлых вычислений для тегов, если `!activity.IsAllDataRequested`.

## 7. Как это выглядит в данных мониторинга (пример корреляции одного инцидента)

Связка трёх сигналов по одному сбою `SupplierApi` для сделки `LS-2026-0412`:

| Столп / Хранилище | Запись / Метрика | Низкая vs высокая кардинальность | Ключевые поля |
| --- | --- | --- | --- |
| **Prometheus** (TSDB) | `resilience_circuit_breaker_state` | Низкая (только сервис и статус) | `target_service="SupplierApi"`, `state="open"`, значение `1` |
| **Loki** (JSON-лог) | `Circuit breaker открылся` | Высокая (индексируются только `app` и `env`) | `trace_id="4bf92f…"`, `deal_no="LS-2026-0412"`, `reason="504"` |
| **Tempo** (Span) | `SupplierApi.GetQuoteAsync` | Высокая (дерево вызовов по `traceparent`) | `trace_id="4bf92f…"`, `duration_ms=2001`, `status="Error"` |

## 8. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Observability/Inject.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Inject.cs): централизованная настройка OpenTelemetry (метрики, трейсинг, экспорт OTLP) и логирования для всех сервисов.
- [`backend/libs/ProductsFlow.Observability/Middleware/RequestContextMiddleware.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Middleware/RequestContextMiddleware.cs): проброс корреляции (`trace_id` и `correlation_id`) в скоупы логов и заголовки ответа.
- [`backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Decorators/MetricsCommandHandlerDecorator.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Core/ProductsFlow.Catalog.Application/Decorators/MetricsCommandHandlerDecorator.cs): декоратор сбора RED-метрик и гистограмм времени выполнения команд без дублирования кода в хендлерах.
- [`backend/libs/ProductsFlow.Messaging.Kafka/Diagnostics/KafkaDiagnostics.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Messaging.Kafka/Diagnostics/KafkaDiagnostics.cs): инжекция и извлечение W3C `traceparent` в заголовках сообщений Kafka.
- [`backend/observability/grafana/productsflow-highload-slo-dashboard.json`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/observability/grafana/productsflow-highload-slo-dashboard.json): готовый дашборд Grafana со SLO, перцентилями latency и состоянием защитных барьеров.

## 9. Развёрнутый рассказ для интервью (~5 минут)

> **1. Три столпа Observability и зачем они связаны (~1 мин).**
> «Мониторинг отвечает на вопрос, жив ли сервис, а **Observability** помогает понять, *почему* система ведёт себя странно, без выкатки нового релиза с дополнительными логами. Мы строим её на OpenTelemetry (`ProductsFlow.Observability/Inject.cs`) и стеке **Grafana**. **Prometheus** собирает метрики RED и USE и показывает, *что* сломалось и когда сработал алерт. **Loki** хранит структурированные JSON-логи с бизнес-контекстом и деталями ошибок. **Tempo** хранит распределённые трейсы и показывает водопад вызовов между микросервисами, БД и брокерами».
>
> **2. Prometheus и Cardinality Explosion (~1 мин).**
> «В Prometheus главная ошибка состоит в том, чтобы класть в лейблы (tags) значения с высокой кардинальностью: `deal_id`, `user_id`, `vin`, `trace_id` или сырой URL с параметрами. Каждая уникальная комбинация лейблов создаёт новый временной ряд (time series) в памяти TSDB, и при росте трафика Prometheus падает по OOM. Поэтому в метриках (как в `MetricsCommandHandlerDecorator.cs` и дашборде `productsflow-highload-slo-dashboard.json`) мы используем строго ограниченные словари лейблов: `service`, `command_name`, `status`, `reason`, `target_service`. Все конкретные ID уходят в логи Loki и теги спанов Tempo».
>
> **3. Сквозной W3C `traceparent` через HTTP, gRPC, RabbitMQ и Kafka (~1 мин).**
> «Быстрому расследованию инцидентов помогает единый `trace_id` через всю цепочку вызовов. Для HTTP и gRPC OpenTelemetry пробрасывает заголовок W3C `traceparent` автоматически. Для асинхронных брокеров (RabbitMQ и Kafka, см. `KafkaDiagnostics.cs`) мы явно инжектим контекст `Activity.Current` в headers сообщения при записи в Outbox и извлекаем на стороне консьюмера. Тогда один клик по `trace_id` из лога Loki через **Derived Fields** открывает в Tempo всю картину от клика в BFF до коммита в PostgreSQL и шага MassTransit Saga».
>
> **4. Живой кейс расследования инцидента за 3 минуты (~1 мин).**
> «Вот как это сработало в бою. Когда внешний шлюз поставщика начал отдавать `504`, в Prometheus сразу сработал алерт `resilience_circuit_breaker_state == 1`. Дежурный открыл дашборд, увидел всплеск fail-fast `503` без роста времени ответа наших БД, открыл лог перехода Circuit Breaker в Loki, кликнул по `trace_id` и в Tempo за секунду увидел причину: наши сервисы отработали за 3 мс, а спан `SupplierApi.GetQuoteAsync` упёрся в 2000 мс таймаута, после чего выключатель спас пул потоков».
>
> **5. Экономика трейсинга и надёжность экспорта (~1 мин).**
> «На высоком RPS хранить 100% трейсов слишком дорого, поэтому на уровне OpenTelemetry Collector мы настраиваем **Tail-based Sampling**. Быстрые успешные запросы пишем с вероятностью 1-5%, а все ошибки, медленный хвост выше p99 и срабатывания Circuit Breaker сохраняем со **100% вероятностью**. При этом критичные ошибки всегда дублируем в `ILogger`, чтобы при внезапном `OOMKill` или `SIGKILL` не потерять информацию из невыгруженного буфера `BatchActivityExportProcessor`».

## 10. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `Tail-based Sampling` | «Чем Tail-based Sampling сложнее Head-based в инфраструктуре OpenTelemetry Collector?» | Чтобы принять решение в конце трейса, все спаны одного `trace_id` от всех подов должны попасть на *один и тот же* инстанс OTel Collector. Для этого нужен load-balancing exporter по `trace_id` и запас RAM под буфер активных трейсов. |
| `Histogram` vs `Summary` в Prometheus | «Почему для расчёта p95 и p99 в кластере из 10 подов нельзя использовать `Summary`, а нужна `Histogram`?» | Перцентили нельзя усреднять между подами. `Histogram` отдаёт бакеты (`le`), которые корректно суммируются по всем подам через `histogram_quantile(0.99, sum(rate(...)) by (le))` (либо применяют современные Native Histograms). |
| `RED` vs `USE` | «В чём разница между методологиями RED и USE?» | **RED** (Rate, Errors, Duration) описывает сервисы и API с точки зрения пользователя. **USE** (Utilization, Saturation, Errors) описывает ресурсы инфраструктуры: CPU, RAM, диск, пул БД и ThreadPool. |
| `Exemplars` | «Как перейти прямо с графика всплеска p99 в Prometheus сразу к конкретному трейсу в Tempo?» | Через **Prometheus Exemplars**. OpenTelemetry прикрепляет к сэмплу гистограммы конкретный `trace_id` медленного запроса, и Grafana рисует кликабельную точку прямо на графике. |
| `Loki` лейблы | «Почему в Loki тоже нельзя добавлять `trace_id` или `order_id` в индексные *labels*, хотя там хранятся логи?» | Loki индексирует только stream labels, как Prometheus. Высококардинальные labels разобьют логи на миллионы микропотоков и резко посадят производительность. ID кладём в *JSON-тело* лога (Structured Metadata и JSON-парсер LogQL). |
