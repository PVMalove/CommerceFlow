# Helm и ArgoCD для Order — Памятка и подсказки

Helm-чарт `helm/order/` управляет развёртыванием всех **4 хостов `Order`** (`api`, `migrator`, `saga-worker`, `outbox-worker`), а манифесты `helm/argocd/` описывают GitOps-доставку в `dev` и `prod`.

---

## 1. Структура каталога

```text
helm/
├── README.md
├── argocd/
│   ├── application-dev.yaml               # Auto-sync (prune + selfHeal)
│   └── application-prod.yaml              # Ручной контролируемый Sync
└── order/
    ├── Chart.yaml
    ├── values.yaml                        # Дефолты: 4 хоста, OTel, GC, PDB, HPA, NetworkPolicy
    ├── values-dev.yaml                    # dev (1 реплика, OTLP dev)
    ├── values-prod.yaml                   # prod (3+ реплики, HPA, PDB, NetworkPolicy)
    └── templates/
        ├── _helpers.tpl                   # order.fullname, order.labels, order.image, order.gcHeapHardLimitPercentHex
        ├── job-migrator.yaml              # PreSync Hook: миграция PostgreSQL + order_saga ДО выкатки
        ├── deployment-api.yaml            # sync-wave "1"
        ├── service-api.yaml               # sync-wave "1"
        ├── ingress.yaml                   # sync-wave "2" (/api/v1/orders и /api/v1/cart, без /metrics)
        ├── deployment-saga-worker.yaml    # sync-wave "2"
        ├── deployment-outbox-worker.yaml  # sync-wave "2"
        ├── pdb.yaml                       # sync-wave "2"
        ├── hpa.yaml                       # sync-wave "2"
        └── networkpolicy.yaml             # sync-wave "2"
```

---

## 2. Ключевые детали шаблонов и секреты

- **Конвертация лимита кучи GC в hex:** в `values.yaml` задаётся десятичное `global.gcHeapHardLimitPercent: 75`, а хелпер `order.gcHeapHardLimitPercentHex` подставляет `"0x4B"` в `DOTNET_GCHeapHardLimitPercent`.
- **HPA и `replicas`:** при включении `api.autoscaling.enabled` или `sagaWorker.autoscaling.enabled` поле `spec.replicas` не рендерится, чтобы избежать конфликта между ArgoCD и HPA.
- **Секреты Kubernetes:**

| Секрет (`values.yaml → secrets.*`) | Ключи | Кто использует |
| --- | --- | --- |
| `order-db-migrator-secret` | `connection-string` | `Migrator` (PostgreSQL Order, права DDL) |
| `order-saga-db-migrator-secret` | `connection-string` | `Migrator` (PostgreSQL `order_saga`, права DDL) |
| `order-db-runtime-secret` | `connection-string` | `API`, `OutboxWorker`, `SagaWorker` (права DML) |
| `order-saga-db-runtime-secret` | `connection-string` | `SagaWorker` (права DML) |
| `order-rabbitmq-secret` | `username`, `password` | `SagaWorker` |

### Локальная проверка Helm

```bash
helm lint backend/services/Order/helm/order \
  -f backend/services/Order/helm/order/values.yaml \
  -f backend/services/Order/helm/order/values-dev.yaml

helm template order backend/services/Order/helm/order \
  -f backend/services/Order/helm/order/values.yaml \
  -f backend/services/Order/helm/order/values-prod.yaml
```
