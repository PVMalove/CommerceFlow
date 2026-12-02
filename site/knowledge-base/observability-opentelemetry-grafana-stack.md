# Сквозная наблюдаемость (стек Grafana): OpenTelemetry, W3C `traceparent`, Loki, Tempo и Prometheus

Конспект на стыке SRE/Resilience и Observability: как связать срабатывания Circuit Breaker со сквозным трейсингом, пробросить W3C `traceparent` через OpenTelemetry в структурированные логи Grafana Loki, настроить переход в Grafana Tempo и защитить Prometheus от взрыва кардинальности (Cardinality Explosion).

## 1. Суть: три столпа наблюдаемости

При срабатывании Circuit Breaker (`Open` / `503 Service Unavailable`) событие фиксируется в спане OpenTelemetry, а стандартный заголовок **W3C `traceparent`** автоматически обогащает структурированные логи в **Grafana Loki**, обеспечивая переход «лог ↔ трейс» в один клик (**Grafana Tempo**). При этом в метриках **Prometheus** хранятся только низкокардинальные лейблы (`target_service`, `state`, `reason`), а динамические идентификаторы (`deal_id`, `user_id`, `trace_id`, `vin`) уходят строго в логи и трейсы.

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
- **Асинхронный `BatchActivityExportProcessor`:** при внезапном `OOMKilled` / `SIGKILL` последние буферизованные спаны могут не успеть уйти в коллектор — критичные ошибки обязательно дублируются в `ILogger`.
- **Микроаллокации контекста:** используйте переиспользуемый `ActivitySource` и избегайте тяжёлых вычислений в тегах, если `!activity.IsAllDataRequested`.

## 7. Как это выглядит в данных мониторинга (пример корреляции одного инцидента)

Связка трёх сигналов по одному сбою `SupplierApi` для сделки `LS-2026-0412`:

| Столп / Хранилище | Запись / Метрика | Низкая vs высокая кардинальность | Ключевые поля |
| --- | --- | --- | --- |
| **Prometheus** (TSDB) | `resilience_circuit_breaker_state` | Низкая (только сервис и статус) | `target_service="SupplierApi"`, `state="open"` → `1` |
| **Loki** (JSON-лог) | `Circuit breaker открылся` | Высокая (индексируется только `app/env`) | `trace_id="4bf92f…"`, `deal_no="LS-2026-0412"`, `reason="504"` |
| **Tempo** (Span) | `SupplierApi.GetQuoteAsync` | Высокая (дерево вызовов по `traceparent`) | `trace_id="4bf92f…"`, `duration_ms=2001`, `status="Error"` |

## Краткий пересказ-ответ для интервью

> «Чтобы находить причину деградации за минуты, мы связываем три столпа стека **Grafana**: **Prometheus** сигналит об аномалии по агрегированным RED/USE-метрикам и состоянию Circuit Breaker строго на **низкокардинальных лейблах** (`target_service`, `state`, `reason` — никаких `deal_id`, `user_id` или `trace_id`, иначе TSDB упадёт по OOM от Cardinality Explosion). При переходе выключателя в `Open` мы фиксируем событие в текущем `Activity` (OpenTelemetry) и пишем структурированный JSON-лог в **Loki**, обогащённый `trace_id` из сквозного заголовка **W3C `traceparent`** (который летит через HTTP, gRPC, RabbitMQ и Kafka). Через правило **Derived Fields** дежурный в один клик переходит из ошибки в Loki в граф спанов **Tempo**, а стоимость хранения на высоком RPS держим под контролем через **Tail-based Sampling** (1% быстрых успешных, 100% ошибок и срабатываний Circuit Breaker)».
