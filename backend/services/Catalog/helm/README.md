# Helm и ArgoCD для Catalog — Памятка и подсказки

Здесь расположен Helm-чарт микросервиса `Catalog` (`helm/catalog/`) для всех **6 хостов** и декларативные манифесты **ArgoCD `Application`** (`helm/argocd/`) для GitOps-развёртывания в `dev` и `prod`.

---

## 1. Структура каталога

```text
helm/
├── README.md                              # Вы здесь
├── argocd/
│   ├── application-dev.yaml               # ArgoCD Application для dev (auto-sync: prune + selfHeal)
│   └── application-prod.yaml              # ArgoCD Application для prod (ручной контролируемый Sync)
└── catalog/
    ├── Chart.yaml                         # Паспорт Helm-чарта (apiVersion: v2)
    ├── values.yaml                        # Базовые значения для всех 6 хостов, OTel, GC, PDB, HPA, NetworkPolicy
    ├── values-dev.yaml                    # Переопределения dev (1 реплика, dev-домен, тег dev, OTLP dev)
    ├── values-prod.yaml                   # Переопределения prod (HPA + PDB + NetworkPolicy, OTLP prod, все 6 хостов)
    └── templates/
        ├── _helpers.tpl                   # Хелперы: catalog.fullname, catalog.labels, catalog.image, catalog.gcHeapHardLimitPercentHex
        ├── job-migrator.yaml              # PreSync Hook: миграция MS SQL + PG Read-Model ДО выкатки API/воркеров
        ├── deployment-api.yaml            # sync-wave "1": HTTP :8080 + gRPC :8081, /metrics scrape, preStop, RollingUpdate maxUnavailable=0
        ├── service-api.yaml               # sync-wave "1": ClusterIP Service (HTTP 8000 + gRPC 50051 h2c)
        ├── ingress.yaml                   # sync-wave "2": /api/v1/products и /api/v1/catalog (без /metrics!)
        ├── deployment-owner-worker.yaml   # sync-wave "2": RabbitMQ user.*.v1 -> MS SQL owner_read_model
        ├── deployment-outbox-worker.yaml  # sync-wave "2": MS SQL Outbox (UPDLOCK, READPAST) -> RabbitMQ
        ├── deployment-search-worker.yaml  # sync-wave "2": RabbitMQ + MS SQL -> OpenSearch
        ├── deployment-readmodel-worker.yaml # sync-wave "2": 4 сервиса -> PostgreSQL Read-Model БД
        ├── pdb.yaml                       # sync-wave "2": PodDisruptionBudget (api, outbox-worker, readmodel-worker)
        ├── hpa.yaml                       # sync-wave "2": HorizontalPodAutoscaler v2 (api, readmodel-worker)
        └── networkpolicy.yaml             # sync-wave "2": Zero-Trust Ingress/Egress правила (включается флагом networkPolicy.enabled)
```

---

## 2. Ключевые настройки `values.yaml` и шаблонов

- **Единый тег для всех 6 образов:** `global.imageRegistry` и `global.imageTag` синхронно обновляют все 6 хостов (`catalog-api`, `catalog-migrator`, `catalog-owner-worker`, `catalog-outbox-worker`, `catalog-search-worker`, `catalog-readmodel-worker`), исключая рассинхронизацию схемы БД и кода.
- **Автоматическая hex-конвертация `DOTNET_GCHeapHardLimitPercent`:** в `values.yaml` задаётся понятный десятичный процент `global.gcHeapHardLimitPercent: 75`, а хелпер `catalog.gcHeapHardLimitPercentHex` в `_helpers.tpl` преобразует его в шестнадцатеричную строку `"0x4B"`, которую требует CoreCLR.
- **Server GC + DATAS vs Workstation GC:**
  - `deployment-api.yaml` и 4 воркера запускаются с `DOTNET_gcServer="1"` и `DOTNET_GCDynamicAdaptationMode={{ .Values.global.gcDynamicAdaptationMode }}` (`"1"` — DATAS);
  - `job-migrator.yaml` запускается с `DOTNET_gcServer="0"` (Workstation GC — быстрее старт и меньше RAM для короткого Job).
- **Zero-502 Graceful Shutdown:** управляется тремя согласованными параметрами в `global`:
  - `preStopSleepSeconds: 5` + `shutdownTimeoutSeconds: "20"` + `terminationGracePeriodSeconds: 30` (5 с запаса до `SIGKILL`).
- **Observability (OpenTelemetry + Prometheus):**
  - `observability.otlpEndpoint`: если не пустой — во все 6 хостов передаются `OTEL_EXPORTER_OTLP_ENDPOINT` и `OTEL_EXPORTER_OTLP_PROTOCOL=grpc`; если пустой — OTLP-экспортёр не подключается;
  - `observability.prometheusEnabled: true` — включает `GET /metrics` в `Host.Api` и добавляет аннотации `prometheus.io/scrape: "true"`, при этом `/metrics` **никогда не попадает в `ingress.yaml`**.
- **HPA и `replicas`:** при `api.autoscaling.enabled: true` (или `readModelWorker.autoscaling.enabled: true`) шаблон опускает поле `spec.replicas`, чтобы ArgoCD и HPA не конфликтовали за число подов!

### Внешние зависимости и секреты (по умолчанию)

| Секрет (`values.yaml → secrets.*`) | Ключи | Кто использует |
| --- | --- | --- |
| `catalog-sqlserver-migrator-secret` | `connection-string` | `Migrator` (MS SQL Server с правами DDL) |
| `catalog-readmodel-db-migrator-secret` | `connection-string` | `Migrator` (PostgreSQL Read-Model с правами DDL) |
| `catalog-sqlserver-runtime-secret` | `connection-string` | `API`, `OwnerWorker`, `OutboxWorker`, `SearchWorker` (DML) |
| `catalog-readmodel-db-secret` | `connection-string` | `API`, `ReadModelWorker` (DML) |
| `catalog-rabbitmq-secret` | `username`, `password` | Все 4 воркера (`Owner`, `Outbox`, `Search`, `ReadModel`) |
| `catalog-storage-secret` | `access-key`, `secret-key` | `API`, `Migrator` (`--bootstrap-storage`) |
| `catalog-redis-secret` *(optional)* | `connection-string` | `API` (кэш 1-й страницы поиска OpenSearch) |

### Локальные команды Helm

```bash
# Проверка шаблонов и правил чарта (dev и prod)
helm lint backend/services/Catalog/helm/catalog \
  -f backend/services/Catalog/helm/catalog/values.yaml \
  -f backend/services/Catalog/helm/catalog/values-dev.yaml

helm lint backend/services/Catalog/helm/catalog \
  -f backend/services/Catalog/helm/catalog/values.yaml \
  -f backend/services/Catalog/helm/catalog/values-prod.yaml

# Локальный рендер итогового YAML (проверка 0x4B, preStop, PDB/HPA/NetworkPolicy)
helm template catalog backend/services/Catalog/helm/catalog \
  -f backend/services/Catalog/helm/catalog/values.yaml \
  -f backend/services/Catalog/helm/catalog/values-prod.yaml

# Прямая установка / обновление без ArgoCD
helm upgrade --install catalog backend/services/Catalog/helm/catalog \
  -n productsflow-dev --create-namespace \
  -f backend/services/Catalog/helm/catalog/values.yaml \
  -f backend/services/Catalog/helm/catalog/values-dev.yaml \
  --set global.imageTag=sha-abc1234
```

---

## 3. GitOps-порядок выкатки в ArgoCD (`PreSync` + `sync-wave`)

1. **Волна 0 (`argocd.argoproj.io/hook: PreSync`):** `job-migrator.yaml` (`--migrate`) применяет миграции MS SQL Server и PostgreSQL Read-Model БД. Аннотация `hook-delete-policy: BeforeHookCreation` очищает предыдущий Job. При ошибке миграции **ArgoCD останавливает деплой**, а старые поды продолжают обслуживать трафик.
2. **Волна 1 (`sync-wave: "1"`):** `deployment-api` и `service-api` (с `RollingUpdate maxUnavailable: 0` и `/health/ready`).
3. **Волна 2 (`sync-wave: "2"`):** `ingress`, 4 воркера (`owner`, `outbox`, `search`, `readmodel`), `pdb`, `hpa` и `networkpolicy`.
4. **Окружения:** `application-dev.yaml` использует `automated` (`prune: true`, `selfHeal: true`); `application-prod.yaml` требует ручного подтверждения Sync после мержа PR с новым `global.imageTag`.
