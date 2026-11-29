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

## 2. Grafana RED / USE & SLO Dashboard

Импортируйте `grafana/productsflow-highload-slo-dashboard.json` в Grafana (или подключите через ConfigMap с меткой `grafana_dashboard: "1"`). Дашборд поддерживает переключение по переменной `$service` и покрывает RED-метрики HTTP, пороги SLO, переходы Circuit Breaker, HTTP 429 и USE-метрики `.NET Runtime` (GC Heap, ThreadPool).
