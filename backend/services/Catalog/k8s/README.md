# Docker и Kubernetes для Catalog — Памятка по файлам и подсказки

Здесь собраны базовые Kubernetes-манифесты для всех **6 хостов `Catalog`** (Polyglot Stack: MS SQL Server Write DB + PostgreSQL Read-Model DB + OpenSearch/Redis + MinIO + RabbitMQ).
Для параметризации по окружениям (`dev`/`prod`) и GitOps-деплоя через ArgoCD см. [`../helm/README.md`](../helm/README.md), а для Jenkins CI — [`../ci/README.md`](../ci/README.md).

---

## 1. Как устроен `../Dockerfile` (6 Multi-stage Targets + GC Tuning)

1. **Контекст сборки — `backend/`:** `Catalog` ссылается на `backend/libs/*` (включая `ProductsFlow.Observability.Core` и `ProductsFlow.Observability`), `global.json`, `Directory.Build.props` и `Directory.Packages.props`. Файл `backend/.dockerignore` исключает `bin/`, `obj/`, `.git/`, `tests/`.
2. **Кэширование слоёв:** сначала копируются `global.json`, `Directory.*.props` и `.csproj` → `dotnet restore` → только потом исходники `libs/` и `services/Catalog/src/`.
3. **Разделение базовых образов (.NET 10):**
   - `api` → `mcr.microsoft.com/dotnet/aspnet:10.0` (ASP.NET Core + Kestrel + gRPC + `ProductsFlow.Observability`).
   - `migrator`, `owner-worker`, `outbox-worker`, `search-worker`, `readmodel-worker` → минимальный `mcr.microsoft.com/dotnet/runtime:10.0` (без ASP.NET Core, используют чистый `ProductsFlow.Observability.Core`).
4. **Тюнинг сборщика мусора (.NET 10 cgroups v2):**
   - **API и 4 долгоживущих воркера:** `DOTNET_gcServer=1` + `DOTNET_GCDynamicAdaptationMode=1` (DATAS динамически адаптирует число куч и бюджет Gen 0 к нагрузке) + `DOTNET_GCHeapHardLimitPercent=0x4B`.
   - **Короткоживущий Job `migrator`:** `DOTNET_gcServer=0` (Workstation GC — быстрый старт, 1 куча, минимальный RSS) + `DOTNET_GCHeapHardLimitPercent=0x4B`.
   - **Почему `0x4B`, а не `"75"`:** переменные среды `DOTNET_GCHeap*` читаются CoreCLR в **шестнадцатеричном формате** (`0x4B` = 75%). Значение `"75"` трактовалось бы как `0x75 = 117%` и игнорировалось! 25% запаса до `limits.memory` защищают процесс от `OOMKilled (Exit 137)` под native-память (JIT, стеки потоков, TLS/OpenSSL, сокеты).
5. **Non-root:** `USER $APP_UID` (UID `1654`), порты `8080` (HTTP/1.1) и `8081` (HTTP/2 h2c gRPC).

### Локальная сборка всех 6 образов

```bash
# Выполнять из директории backend/
docker build -f services/Catalog/Dockerfile --target api              -t productsflow/catalog-api:dev .
docker build -f services/Catalog/Dockerfile --target migrator         -t productsflow/catalog-migrator:dev .
docker build -f services/Catalog/Dockerfile --target owner-worker     -t productsflow/catalog-owner-worker:dev .
docker build -f services/Catalog/Dockerfile --target outbox-worker    -t productsflow/catalog-outbox-worker:dev .
docker build -f services/Catalog/Dockerfile --target search-worker    -t productsflow/catalog-search-worker:dev .
docker build -f services/Catalog/Dockerfile --target readmodel-worker -t productsflow/catalog-readmodel-worker:dev .
```

---

## 2. Карта манифестов `k8s/`

| Файл | Ресурс K8s | Назначение |
| --- | --- | --- |
| `deployment-api.yaml` | `Deployment` | `catalog-api` (HTTP `8080` + gRPC `8081`), `RollingUpdate maxUnavailable: 0`, `startupProbe` + `/health/live` + `/health/ready`, Prometheus scrape аннотации, `preStop: sleep 5`, OTLP gRPC |
| `service-api.yaml` | `Service` (`ClusterIP`) | Внутренняя точка входа `catalog-service`: `8000 → 8080` (HTTP) и `50051 → 8081` (`appProtocol: kubernetes.io/h2c` для gRPC из `Order`) |
| `ingress.yaml` | `Ingress` | Внешний HTTP-трафик строго по путям `/api/v1/products` и `/api/v1/catalog` (**`/metrics` и `/health/*` НЕ публикуются наружу!**) |
| `job-migrator.yaml` | `Job` | Одноразовая Polyglot-миграция (`--migrate`: MS SQL Server Write DB + PostgreSQL Read-Model DB), Workstation GC (`DOTNET_gcServer=0`), отдельные DDL-секреты, `ttlSecondsAfterFinished: 600` |
| `deployment-owner-worker.yaml` | `Deployment` | Потребитель RabbitMQ (`user.*.v1` → `owner_read_model` в MS SQL Server) |
| `deployment-outbox-worker.yaml` | `Deployment` | Публикатор Outbox MS SQL Server → RabbitMQ (`replicas: 2`, безопасный параллелизм за счёт `WITH (UPDLOCK, READPAST, ROWLOCK)`) |
| `deployment-search-worker.yaml` | `Deployment` | Индексатор OpenSearch (`CatalogSqlServer__*` + `CatalogSearch__*` + `CatalogSearchWorker__*`, порт метрик `9100`) |
| `deployment-readmodel-worker.yaml` | `Deployment` | Изолированный 6-й хост (4 сервиса → PostgreSQL Read-Model `catalog_product_cards`, `CatalogReadModelPostgres__*` + `CatalogReadModelWorker__*`, 0 доступа к MS SQL/OpenSearch/MinIO) |
| `pdb.yaml` | `PodDisruptionBudget` (3 шт.) | Гарантирует доступность `catalog-api`, `catalog-outbox-worker` и `catalog-readmodel-worker` при обновлении и drain нод |
| `hpa-api.yaml` | `HorizontalPodAutoscaler` (`autoscaling/v2`, 2 шт.) | Автомасштабирование `catalog-api` и `catalog-readmodel-worker` по CPU (70%) с мягким `scaleDown` stabilization window (180 s) |
| `networkpolicy.yaml` | `NetworkPolicy` (2 шт.) | Zero-Trust изоляция: входящий трафик в `catalog-api` только от Ingress, `monitoring` (scrape `/metrics`) и сервисов `productsflow`; исходящий — только к DNS (`53`) и необходимым портам БД/брокера/OTel |

---

## 3. Секции конфигурации (синхронизация с `IOptionsMonitor` в коде)

| Хост | Секции env | Секреты `secretKeyRef` |
| --- | --- | --- |
| `catalog-api` | `CatalogSqlServer`, `CatalogReadModelPostgres`, `CatalogSearch`, `CatalogStorage`, `Identity`, `Observability`, `OTEL_EXPORTER_OTLP_*` | `catalog-sqlserver-runtime-secret`, `catalog-readmodel-db-secret`, `catalog-storage-secret`, `catalog-redis-secret` (optional) |
| `catalog-migrator` | `CatalogSqlServer`, `CatalogReadModelPostgres`, `CatalogSearch`, `CatalogStorage`, `Observability`, `OTEL_EXPORTER_OTLP_*` | `catalog-sqlserver-migrator-secret` (DDL), `catalog-readmodel-db-migrator-secret` (DDL), `catalog-storage-secret` |
| `catalog-owner-worker` | `CatalogSqlServer`, `RabbitMq`, `Observability`, `OTEL_EXPORTER_OTLP_*` | `catalog-sqlserver-runtime-secret`, `catalog-rabbitmq-secret` |
| `catalog-outbox-worker` | `CatalogSqlServer`, `RabbitMq`, `Observability`, `OTEL_EXPORTER_OTLP_*` | `catalog-sqlserver-runtime-secret`, `catalog-rabbitmq-secret` |
| `catalog-search-worker` | `CatalogSqlServer`, `CatalogSearch`, `CatalogSearchWorker`, `Observability`, `OTEL_EXPORTER_OTLP_*` | `catalog-sqlserver-runtime-secret`, `catalog-rabbitmq-secret` |
| `catalog-readmodel-worker` | `CatalogReadModelPostgres`, `CatalogReadModelWorker`, `Observability`, `OTEL_EXPORTER_OTLP_*` | `catalog-readmodel-db-secret`, `catalog-rabbitmq-secret` |

---

## 4. Zero-502 Graceful Shutdown (формула таймингов)

При удалении пода Kubernetes **одновременно** запускает удаление IP из `Endpoints`/`iptables` (занимает 1–3 с) и остановку контейнера. Без `preStop` Kestrel успевает закрыть порт раньше, чем `kube-proxy` обновит правила, и клиенты ловят `502 Bad Gateway`.

```text
T=0s    Pod -> Terminating; kube-proxy убирает IP из балансировки
T=0..5s lifecycle.preStop: ["sleep", "5"]  (под ещё принимает хвост трафика)
T=5s    kubelet отправляет SIGTERM процессу dotnet
T=5..25s HostOptions.ShutdownTimeout = 20s (Observability__ShutdownTimeoutSeconds=20):
         Kestrel/gRPC и RabbitMQ воркеры завершают активные запросы/ACK
T<=25s  Чистый Exit 0 (+5s резерв до SIGKILL на T=30s = terminationGracePeriodSeconds)
```

---

## 5. Команды `kubectl`

```bash
# Проверка синтаксиса всех манифестов без применения
kubectl apply --dry-run=client -f backend/services/Catalog/k8s/

# Шаг 1: прогнать Polyglot-миграции (MS SQL + PostgreSQL Read-Model) и дождаться успеха
kubectl apply -f backend/services/Catalog/k8s/job-migrator.yaml
kubectl wait --for=condition=complete job/catalog-migrator --timeout=120s

# Шаг 2: выкатить API, воркеры, PDB, HPA, NetworkPolicy и Ingress
kubectl apply -f backend/services/Catalog/k8s/
kubectl rollout status deployment/catalog-api
```
