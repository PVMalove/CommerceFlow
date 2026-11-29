# Observability-as-Code (SLI/SLO, PrometheusRule, Grafana)

Репозиторий содержит готовые артефакты мониторинга для всех 5 мигрированных микросервисов (`Catalog`, `Identity`, `Order`, `Inventory`, `Support`) согласно `highload_architecture.md` §10.

## 1. PrometheusRule (алертинг SLO)

Каждый Helm-чарт содержит шаблон `templates/prometheusrule.yaml` (`monitoring.coreos.com/v1`):

- `services/Catalog/helm/catalog/templates/prometheusrule.yaml` — API P99 < 100 ms, Search P99 < 200 ms, 5xx < 0.5%, Circuit Breaker, 429 spike
- `services/Identity/helm/identity/templates/prometheusrule.yaml` — API P99 < 100 ms, 5xx < 0.5%, Keycloak Circuit Breaker, 429 spike
- `services/Order/helm/order/templates/prometheusrule.yaml` — Checkout success > 99.5%, API P99 < 250 ms, 5xx < 0.5%, Catalog Circuit Breaker
- `services/Inventory/helm/inventory/templates/prometheusrule.yaml` — API P99 < 100 ms, 5xx < 0.5%, 429 spike
- `services/Support/helm/support/templates/prometheusrule.yaml` — API P99 < 150 ms, 5xx < 0.5%, Downstream Circuit Breaker, 429 spike

По умолчанию создание ресурса `PrometheusRule` выключено (`observability.prometheusRule.enabled: false`), чтобы не требовать CRD `monitoring.coreos.com/v1` в локальных/dev кластерах. В кластере с `kube-prometheus-stack` включается через:

```yaml
observability:
  prometheusRule:
    enabled: true
    labels:
      release: kube-prometheus-stack
```

## 2. Grafana Dashboards (LGTM + k6 Suite)

Все дашборды лежат в `grafana/` и автоматически провизионируются в локальной Grafana (`http://localhost:3000`, папка **ProductsFlow**), а между ними настроена сквозная навигация в верхней панели:

| Дашборд | Файл | Локальный URL | Назначение |
| :--- | :--- | :--- | :--- |
| **Fleet Health & Microservices Overview** | `grafana/productsflow-fleet-health-dashboard.json` | `http://localhost:3000/d/productsflow-fleet-health` | Здоровье всего флота (6 API + 13 Bulkhead-воркеров): матрица сервисов, RPS, 4xx/429/5xx, P95, CPU, RAM, GC Heap/Allocations, ThreadPool, Kestrel |
| **Top Hotspots, Errors & Events** | `grafana/productsflow-top-hotspots-events-dashboard.json` | `http://localhost:3000/d/productsflow-top-hotspots` | Топ-N самых нагруженных, медленных и ошибочных маршрутов, топ .NET-исключений, Rate Limiter, топ CQRS/OpenSearch/Cache/Outbox-метрик, топ Tempo-спанов и зависимостей, топ категорий логов Loki и потребителей RAM |
| **Logs (Loki) & Traces (Tempo) Explorer** | `grafana/productsflow-logs-traces-explorer-dashboard.json` | `http://localhost:3000/d/productsflow-logs-traces` | Централизованный разбор логов (фильтры `$service`, `$severity`, `$search`, авто-поток Warning/Error, кликабельный `trace_id` → Tempo), список трейсов Tempo и P95 по спанам |
| **k6 Load Testing & Capacity** | `grafana/productsflow-k6-loadtest-dashboard.json` | `http://localhost:3000/d/productsflow-k6-loadtest` | Нагрузочное тестирование `k6` (VUs, RPS по маршрутам/статусам, P99 duration/TTFB, pass rate проверок) рядом с нагрузкой на Storefront/Catalog (2xx vs 429, P95/P99, CPU) |
| **Highload RED / USE & SLO** | `grafana/productsflow-highload-slo-dashboard.json` | `http://localhost:3000/d/productsflow-highload-slo` | Фокусный RED/USE и SLO дашборд по выбранному сервису (`$service`) |
