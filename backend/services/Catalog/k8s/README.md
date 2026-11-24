# Docker и Kubernetes для Catalog — Памятка по файлам и подсказки

Здесь собраны базовые ("сырые") Kubernetes-манифесты для всех 5 хостов `Catalog` (Схема A).
Для шаблонизации по окружениям (`dev`/`prod`) и GitOps-деплоя через ArgoCD см. [`../helm/README.md`](../helm/README.md), а для сборки и прогона пайплайна — [`../ci/README.md`](../ci/README.md).

---

## 1. Как устроен `../Dockerfile` (Docker)

1. **Контекст сборки — `backend/`, а не папка сервиса:**
   - `Catalog` ссылается на общие библиотеки `backend/libs/*`, `global.json`, `Directory.Build.props` и `Directory.Packages.props`, поэтому сборка всегда запускается с контекстом `backend/` и флагом `-f services/Catalog/Dockerfile`.
   - Файл `backend/.dockerignore` отсекает `bin/`, `obj/`, `.git/`, `tests/` до отправки контекста в Docker daemon — это ускоряет сборку и не тащит локальные артефакты в образ.
2. **Кэширование слоёв (`COPY *.csproj` → `dotnet restore` → `COPY src`):**
   - Сначала копируются только `global.json`, `Directory.*.props` и `.csproj`, затем выполняется `dotnet restore`.
   - Пока зависимости не изменились, Docker берёт слой с восстановленными NuGet-пакетами из кэша и пересобирает только слои после `COPY libs/` и `COPY services/Catalog/src/`.
3. **Multi-stage сборка и `--target`:**
   - Один `Dockerfile` собирает 5 разных лёгких образов через `--target`: `api`, `migrator`, `owner-worker`, `outbox-worker`, `search-worker`.
   - SDK (`mcr.microsoft.com/dotnet/sdk:10.0`, ~850 MB) остаётся в стадии `build` и **не попадает** в финальный образ.
   - Финальный образ `api` берёт `aspnet:10.0` (содержит ASP.NET Core / Kestrel / gRPC), а воркеры и мигратор — ещё более компактный `runtime:10.0`.
   - `/p:UseAppHost=false` отключает генерацию лишнего нативного лаунчера, так как запуск идёт через `ENTRYPOINT ["dotnet", "...dll"]`.
4. **Запуск без root (`USER $APP_UID`):**
   - Официальные образы .NET 8/10 содержат встроенного непривилегированного пользователя `app` (UID `1654`), а порт HTTP по умолчанию `8080` (порты < 1024 без root не биндятся).

### Команды локальной сборки образов

```bash
# Выполнять из корня backend/ (или передать путь backend/ последним аргументом)
docker build -f services/Catalog/Dockerfile --target api           -t productsflow/catalog-api:dev backend/
docker build -f services/Catalog/Dockerfile --target migrator      -t productsflow/catalog-migrator:dev backend/
docker build -f services/Catalog/Dockerfile --target owner-worker  -t productsflow/catalog-owner-worker:dev backend/
docker build -f services/Catalog/Dockerfile --target outbox-worker -t productsflow/catalog-outbox-worker:dev backend/
docker build -f services/Catalog/Dockerfile --target search-worker -t productsflow/catalog-search-worker:dev backend/
```

---

## 2. Как устроены манифесты в `k8s/` (Kubernetes)

| Файл | Ресурс K8s | Назначение |
| --- | --- | --- |
| `deployment-api.yaml` | `Deployment` | Управляет подами `catalog-api` (HTTP `8080`, gRPC `8081`), перезапускает при сбоях и выполняет rolling update |
| `service-api.yaml` | `Service` (`ClusterIP`) | Внутренняя стабильная точка входа `catalog-service`: порт `8000 → 8080` (HTTP) и `50051 → 8081` (`h2c` / gRPC для `Order`) |
| `ingress.yaml` | `Ingress` | Внешняя маршрутизация HTTP-трафика `/api/v1/products` на сервис `catalog-service` |
| `job-migrator.yaml` | `Job` | Одноразовая задача миграции БД (`--migrate`), завершается с `exit 0` и сама очищается через `ttlSecondsAfterFinished: 600` |
| `deployment-owner-worker.yaml` | `Deployment` | Потребитель RabbitMQ (`user.*.v1` → `owner_read_model`) |
| `deployment-outbox-worker.yaml` | `Deployment` | Издатель outbox (`replicas: 2`, безопасный параллелизм за счёт блокировки с пропуском занятых строк) |
| `deployment-search-worker.yaml` | `Deployment` | Индексатор OpenSearch (отдельный порт `9100` для сбора Prometheus-метрик) |

### Подсказки по полям манифестов Kubernetes
- **`Deployment` vs `Job`:** `Deployment` следит, чтобы заданное число подов работало *постоянно* (если контейнер вышел — kubelet перезапустит его). `Job` запускает контейнер *до успешного завершения* (`restartPolicy: OnFailure`, не более `backoffLimit: 3` попыток) — именно так запускают миграции БД.
- **`selector.matchLabels` и `template.metadata.labels`:** `Deployment` и `Service` находят «свои» поды по совпадению меток (`app.kubernetes.io/name: catalog-api`). Если метки не совпадут, `Service` не получит ни одного `Endpoint`.
- **`livenessProbe` vs `readinessProbe` (в `deployment-api.yaml`):**
  - `livenessProbe` отвечает на вопрос «жив ли процесс?» — при провале kubelet **перезапускает** контейнер.
  - `readinessProbe` отвечает на вопрос «готов ли под принимать трафик?» — при провале под **убирается из балансировки `Service`**, но не убивается.
- **`resources.requests` vs `resources.limits`:**
  - `requests` — сколько CPU/RAM Kubernetes **гарантирует** поду при планировании на ноду (`kube-scheduler`).
  - `limits` — жёсткий потолок: при превышении CPU-лимита контейнер троттлится, при превышении RAM-лимита ядро Linux убивает процесс (`OOMKilled`, код `137`).
  - `DOTNET_GCHeapHardLimitPercent: "75"` держит управляемую кучу .NET в пределах 75% от `limits.memory`, оставляя запас под нативную память (JIT, стеки потоков, сокеты).
- **`securityContext`:** `runAsNonRoot: true`, `allowPrivilegeEscalation: false`, `readOnlyRootFilesystem: true`, `capabilities.drop: ["ALL"]` — базовый hardening контейнера в Kubernetes.
- **`secretKeyRef` (разделение секретов):** пароли и строки подключения никогда не пишутся в YAML открытым текстом; `job-migrator.yaml` читает `catalog-db-migrator-secret` (DDL-права), а API и воркеры — `catalog-db-runtime-secret` (только DML).
- **`appProtocol: kubernetes.io/h2c` (в `service-api.yaml`):** подсказывает ingress-контроллерам и service mesh, что порт `50051` говорит по HTTP/2 cleartext (gRPC внутри кластера).

### Базовые команды `kubectl` (для локальной отладки)

```bash
# Проверка валидности манифестов без применения в кластер
kubectl apply --dry-run=client -f backend/services/Catalog/k8s/

# Сначала прогнать Job миграции и дождаться завершения
kubectl apply -f backend/services/Catalog/k8s/job-migrator.yaml
kubectl wait --for=condition=complete job/catalog-migrator --timeout=120s

# Затем выкатить API, Service, Ingress и воркеры
kubectl apply -f backend/services/Catalog/k8s/
kubectl rollout status deployment/catalog-api
```
