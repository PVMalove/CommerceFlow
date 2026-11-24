# Helm и ArgoCD для Catalog — Памятка и подсказки

Здесь лежит Helm-чарт микросервиса `Catalog` (`helm/catalog/`) и декларативные манифесты **ArgoCD `Application`** (`helm/argocd/`) для GitOps-развёртывания в окружения `dev` и `prod`.

---

## 1. Структура каталога

```text
helm/
├── README.md                        # Ты здесь
├── argocd/
│   ├── application-dev.yaml         # ArgoCD Application для dev (auto-sync: prune + selfHeal)
│   └── application-prod.yaml        # ArgoCD Application для prod (контролируемый ручной Sync)
└── catalog/
    ├── Chart.yaml                   # Паспорт Helm-чарта (apiVersion: v2)
    ├── values.yaml                  # Общие дефолты для всех 6 хостов
    ├── values-dev.yaml              # Переопределения dev (1 реплика, dev-домен, тег dev)
    ├── values-prod.yaml             # Переопределения prod (2–3 реплики, prod-домен, семвер-тег)
    └── templates/
        ├── _helpers.tpl             # Переиспользуемые хелперы имён, меток и образов
        ├── job-migrator.yaml        # PreSync Hook: миграция БД ДО выкатки API и воркеров
        ├── deployment-api.yaml      # sync-wave "1": HTTP + gRPC API
        ├── service-api.yaml         # sync-wave "1": ClusterIP Service (HTTP 8000 + gRPC 50051)
        ├── ingress.yaml             # sync-wave "2": Ingress (если ingress.enabled = true)
        ├── deployment-owner-worker.yaml  # sync-wave "2"
        ├── deployment-outbox-worker.yaml # sync-wave "2"
        └── deployment-search-worker.yaml # sync-wave "2"
```

---

## 2. Как работает Helm (подсказки по файлам чарта)

- **`Chart.yaml`:** метаданные пакета (`name`, `version` чарта, `appVersion` приложения).
- **Наложение `values`:** Helm читает сначала `values.yaml`, а затем поверх него накладывает `values-dev.yaml` или `values-prod.yaml` (порядок в `valueFiles` важен — последний файл побеждает!).
- **`_helpers.tpl`:** содержит шаблонные функции (`catalog.fullname`, `catalog.labels`, `catalog.image`), чтобы не дублировать одинаковые блоки и ограничение длины DNS-имён Kubernetes (63 символа).
- **Общий тег для всех 6 образов:** `global.imageRegistry` и `global.imageTag` управляют тегом сразу всех 6 хостов (`catalog-api`, `catalog-migrator`, `catalog-owner-worker`, `catalog-outbox-worker`, `catalog-search-worker`, `catalog-readmodel-worker`), гарантируя, что схема мигратора и код API/воркеров всегда одной версии.

### Внешние зависимости и секреты

Чарт предполагает доступные SQL Server, PostgreSQL, RabbitMQ, OpenSearch, Redis, MinIO/S3 и Identity. Для S3 задайте `config.storageEndpoint` внутри кластера и доступный клиентам `config.storagePublicEndpoint`. Bucket должен быть создан заранее. Адреса можно переопределять в values окружения.

| Секрет по умолчанию | Ключи | Кто использует |
| --- | --- | --- |
| `catalog-db-migrator-secret` | `connection-string` | Migrator, SQL Server с правами DDL |
| `catalog-readmodel-migrator-secret` | `connection-string` | Migrator, PostgreSQL read model с правами DDL |
| `catalog-db-runtime-secret` | `connection-string` | API, OwnerWorker, OutboxWorker и SearchWorker |
| `catalog-readmodel-db-secret` | `connection-string` | API и ReadModelWorker |
| `catalog-rabbitmq-secret` | `username`, `password` | Четыре воркера |
| `catalog-storage-secret` | `access-key`, `secret-key` | API |
| `catalog-redis-secret` | `connection-string` | API |

Задавайте `global.gcHeapHardLimitPercent` в десятичных процентах. Helm преобразует его в шестнадцатеричное значение для .NET, поэтому 75% передаётся как `0x4B`. [Настройки GC в .NET](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/garbage-collector#heap-hard-limit-percent)

После установки проверяйте успешное завершение Job миграций, доступность `/health/ready` API и подписку воркеров в логах. Успешный `helm lint` проверяет шаблоны. Готовность приложений и связи с зависимостями проверяются на запущенном релизе. Kubernetes даёт readiness probe три секунды, чтобы приложение успело завершить проверки БД под своим двухсекундным дедлайном.

### Полезные локальные команды Helm

```bash
# Проверить синтаксис шаблонов и правила Helm
helm lint backend/services/Catalog/helm/catalog \
  -f backend/services/Catalog/helm/catalog/values.yaml \
  -f backend/services/Catalog/helm/catalog/values-dev.yaml

# Отрендерить итоговый YAML локально (без доступа к кластеру) и проверить глазами
helm template catalog backend/services/Catalog/helm/catalog \
  -f backend/services/Catalog/helm/catalog/values.yaml \
  -f backend/services/Catalog/helm/catalog/values-dev.yaml

# Пробная установка / обновление напрямую через Helm (если без ArgoCD)
helm upgrade --install catalog backend/services/Catalog/helm/catalog \
  -n productsflow-dev --create-namespace \
  -f backend/services/Catalog/helm/catalog/values.yaml \
  -f backend/services/Catalog/helm/catalog/values-dev.yaml \
  --set global.imageTag=sha-abc1234
```

---

## 3. Как работает ArgoCD (GitOps-подсказки)

1. **Git как единственный источник истины:**
   - Jenkins CI собирает и пушит 6 Docker-образов и обновляет `global.imageTag` в `values-dev.yaml` (или открывает PR на `values-prod.yaml`).
   - ArgoCD сам отслеживает репозиторий из `spec.source.repoURL` / `path` и приводит состояние кластера к Git.
2. **Порядок выкатки (`PreSync` + `sync-wave`):**
   - **Шаг 0 (`argocd.argoproj.io/hook: PreSync`):** запускается `job-migrator.yaml` (`--migrate`). Аннотация `hook-delete-policy: BeforeHookCreation` удаляет старый Job перед новым запуском. Если миграция упала — **ArgoCD останавливает деплой**, старые поды API продолжают работать!
   - **Волна 1 (`argocd.argoproj.io/sync-wave: "1"`):** выкатываются `deployment-api` и `service-api`.
   - **Волна 2 (`argocd.argoproj.io/sync-wave: "2"`):** выкатываются `ingress`, `owner-worker`, `outbox-worker`, `search-worker` и `readmodel-worker`.
3. **Разница `application-dev.yaml` и `application-prod.yaml`:**
   - В `dev` включён `automated` (`prune: true` удаляет убранные из Git ресурсы, `selfHeal: true` откатывает ручные правки в кластере).
   - В `prod` блок `automated` отсутствует — после мержа PR с новым тегом деплой подтверждается вручную в UI/CLI ArgoCD.
4. **`finalizers: resources-finalizer.argocd.argoproj.io`:** при удалении `Application` ArgoCD каскадно удалит все ресурсы релиза в целевом namespace.
5. **Подключение `Application` в кластере:**
   ```bash
   kubectl apply -f backend/services/Catalog/helm/argocd/application-dev.yaml
   ```
   *(При переносе в свой репозиторий замени `spec.source.repoURL` и при необходимости `targetRevision`.)*
