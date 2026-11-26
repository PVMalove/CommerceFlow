# Docker и Kubernetes для Order — Памятка по файлам и подсказки

Здесь собраны базовые Kubernetes-манифесты для всех **4 хостов `Order`** (PostgreSQL + Saga Orchestrator + Apache Kafka).
Для параметризации по окружениям (`dev`/`prod`) и GitOps-деплоя через ArgoCD см. [`../helm/README.md`](../helm/README.md), а для Jenkins CI — [`../ci/README.md`](../ci/README.md).

---

## 1. Как устроен `../Dockerfile` (4 Multi-stage Targets + GC Tuning)

1. **Контекст сборки — `backend/`:** `Order` ссылается на `backend/libs/*`, `global.json`, `Directory.Build.props` и `Directory.Packages.props`.
2. **Разделение базовых образов (.NET 10):**
   - `api` → `mcr.microsoft.com/dotnet/aspnet:10.0` (ASP.NET Core + Kestrel + `ProductsFlow.Observability`).
   - `migrator`, `saga-worker`, `outbox-worker` → минимальный `mcr.microsoft.com/dotnet/runtime:10.0` (без `Microsoft.AspNetCore.App`, используют `ProductsFlow.Observability.Core`).
3. **Настройка GC (.NET 10 cgroups v2):**
   - `api`, `saga-worker`, `outbox-worker`: `DOTNET_gcServer=1` + `DOTNET_GCDynamicAdaptationMode=1` (DATAS) + `DOTNET_GCHeapHardLimitPercent=0x4B` (75% в шестнадцатеричном формате CoreCLR; десятичная строка `"75"` трактовалась бы как `0x75 = 117%`!).
   - `migrator`: `DOTNET_gcServer=0` (Workstation GC — быстрый старт и низкий RSS для короткого Job) + `DOTNET_GCHeapHardLimitPercent=0x4B`.
4. **Безопасность:** запуск от `USER $APP_UID`, `readOnlyRootFilesystem: true`, `allowPrivilegeEscalation: false`, `capabilities.drop: ["ALL"]`.

```bash
# Локальная сборка из директории backend/
docker build -f services/Order/Dockerfile --target api           -t productsflow/order-api:dev .
docker build -f services/Order/Dockerfile --target migrator      -t productsflow/order-migrator:dev .
docker build -f services/Order/Dockerfile --target saga-worker   -t productsflow/order-saga-worker:dev .
docker build -f services/Order/Dockerfile --target outbox-worker -t productsflow/order-outbox-worker:dev .
```

---

## 2. Карта манифестов `k8s/`

| Файл | Ресурс K8s | Назначение |
| --- | --- | --- |
| `deployment-api.yaml` | `Deployment` | `order-api` (HTTP `8080`, `RollingUpdate maxUnavailable: 0`, `startupProbe`/`/health/live`/`/health/ready`, Prometheus `/metrics`, `preStop: sleep 5`) |
| `service-api.yaml` | `Service` (`ClusterIP`) | Внутренняя точка входа `order-service` (`8000 → 8080`) |
| `ingress.yaml` | `Ingress` | Внешние маршруты `/api/v1/orders` и `/api/v1/cart` (**`/metrics` и `/health/*` наружу не открываются!**) |
| `job-migrator.yaml` | `Job` | Одноразовая миграция основной БД PostgreSQL и схемы `order_saga` (`--migrate`), Workstation GC, DDL-секреты |
| `deployment-saga-worker.yaml` | `Deployment` | Воркер оркестратора саги MassTransit + диспетчер таймаутов + опциональный Kafka-consumer ответов саги (`replicas: 2`) |
| `deployment-outbox-worker.yaml` | `Deployment` | Изолированный воркер PostgreSQL Outbox (`FOR UPDATE SKIP LOCKED`) → Apache Kafka (`replicas: 2`) |
| `pdb.yaml` | `PodDisruptionBudget` (3 шт.) | Защита доступности `order-api`, `order-saga-worker` и `order-outbox-worker` при обслуживании нод |
| `hpa.yaml` | `HorizontalPodAutoscaler` (2 шт.) | Автомасштабирование `order-api` и `order-saga-worker` по CPU (70%, `scaleDown` stabilization 180 s) |
| `networkpolicy.yaml` | `NetworkPolicy` (2 шт.) | Zero-Trust Ingress/Egress (PostgreSQL `5432`, Kafka `9092/9093`, RabbitMQ `5672`, HTTP `8000`, OTLP `4317`, HTTPS `443`) |

---

## 3. Zero-502 Graceful Shutdown

`preStop: sleep 5` (синхронизация `kube-proxy`/`iptables`) + `Observability__ShutdownTimeoutSeconds=20` (`HostOptions.ShutdownTimeout`) + буфер `5s` = `terminationGracePeriodSeconds: 30`.

```bash
kubectl apply --dry-run=client -f backend/services/Order/k8s/
kubectl apply -f backend/services/Order/k8s/job-migrator.yaml
kubectl wait --for=condition=complete job/order-migrator --timeout=120s
kubectl apply -f backend/services/Order/k8s/
```
