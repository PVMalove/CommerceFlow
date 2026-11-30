# ProductsFlow — Групповая архитектура деплоя (Docker Compose, Kubernetes, Jenkins)

> **Единая топология из 9 логических групп (+ `10-loadtest`)**, синхронизированная 1-к-1 между **Docker Compose** (`deploy/docker/`), **Kubernetes / ArgoCD** (`deploy/k8s/`) и **Jenkins CI/CD** (`deploy/jenkins/`).
>
> Сервис `Payment` намеренно оставлен на паузе и не входит в активные группы.

---

## 1. Правила именования (без суффикса `-1`)

| Уровень | Формат имени | Примеры | Ограничения платформы |
| :--- | :--- | :--- | :--- |
| **Docker `container_name`** (DEV) | `${CONTAINER_PREFIX:-pf}-<service>` | `pf-keycloak`, `pf-catalog-api`, `pf-catalog-db`, `pf-grafana` | Без суффикса `-1`. Одноразовые `--rm` задачи (`*-init`, `*-migrator`, `k6`) намеренно без фиксированного `container_name` |
| **Docker `container_name`** (TEST / PROD / CI) | `pf-test-<service>` / `pf-prod-<service>` / `pf-ci-<build>-<service>` | `pf-test-storefront-api`, `pf-prod-catalog-api` | Параллельный запуск DEV + TEST + CI на одном хосте без конфликтов |
| **Docker Compose проект (`-p` / `name:`)** | `${COMPOSE_GROUP_PREFIX:-productsflow}-<group>` | `productsflow-infra`, `productsflow-catalog`, `productsflow-storefront` | Compose v2 требует lowercase; оркестратор `stack.sh` принудительно передаёт `-p` и очищает `COMPOSE_PROJECT_NAME` |
| **Kubernetes Namespace** | `productsflow-<group>` | `productsflow-infra`, `productsflow-catalog`, `productsflow-storefront` | Стандарт RFC 1123 (только lowercase DNS-label) |
| **Jenkins UI папки** | `productsFlow/<tier>/<job>` | `productsFlow/platform/full-stand-k6`, `productsFlow/infra/infra`, `productsFlow/services/catalog` | Автопровизионинг через JCasC + Job DSL |

---

## 2. Матрица групп и порядок зависимостей

Все Docker-группы подключаются к общей внешней сети (`${NETWORK_NAME:-productsflow-net}` для DEV, `productsflow-test-net` для TEST, `productsflow-prod-net` для PROD), поэтому внутренние DNS-имена сервисов (`redis`, `kafka`, `rabbitmq`, `catalog-api`, `catalog-db`, `keycloak` и т.д.) работают между группами без изменений в C#-коде.

| # | Группа | Compose проект / K8s Namespace | ArgoCD `sync-wave` | Jenkins Job | Состав контейнеров (DEV) | Одноразовые задачи (`--rm`) |
| :---: | :--- | :--- | :---: | :--- | :--- | :--- |
| `01` | **infra** | `productsflow-infra` | `0` | `productsFlow/infra/infra` | `redis`, `rabbitmq`, `kafka`, `kafka-ui`, `opensearch`, `minio` (6) | `kafka-init`, `minio-init` |
| `02` | **observability** | `productsflow-observability` | `0` | `productsFlow/infra/observability` | `otel-collector`, `loki`, `tempo`, `prometheus`, `grafana` (5) | — |
| `03` | **identity** | `productsflow-identity` | `1` | `productsFlow/services/identity` | `identity-db`, `keycloak-db`, `keycloak`, `identity-api`, `identity-outbox-worker`, `identity-keycloak-worker` (6) | `keycloak-init`, `identity-migrator` |
| `04` | **catalog** | `productsflow-catalog` | `2` | `productsFlow/services/catalog` | `catalog-db`, `catalog-mssql`, `catalog-api`, `catalog-owner-worker`, `catalog-outbox-worker`, `catalog-search-worker`, `catalog-readmodel-worker` (7) | `mssql-init`, `catalog-migrator` |
| `05` | **order** | `productsflow-order` | `2` | `productsFlow/services/order` | `order-db`, `order-saga-db`, `order-api`, `order-outbox-worker`, `order-saga-worker` (5) | `order-migrator` |
| `06` | **inventory** | `productsflow-inventory` | `2` | `productsFlow/services/inventory` | `inventory-db`, `inventory-mongodb`, `inventory-api`, `inventory-outbox-worker`, `inventory-saga-worker`, `inventory-readmodel-worker` (6) | `inventory-migrator` |
| `07` | **support** | `productsflow-support` | `2` | `productsFlow/services/support` | `support-db`, `support-api`, `support-ticket-worker`, `support-telegram-worker`, `support-web` (5) + опц. профиль `voice`: `support-whisper`, `support-voice-worker` | `support-migrator` |
| `08` | **storefront** | `productsflow-storefront` | `3` | `productsFlow/services/storefront` | `storefront-api` (1) — единственный внешний BFF-периметр | — |
| `09` | **ci** | `productsflow-ci` | `4` | *(управляет пайплайнами)* | `jenkins` (1, опционально: `make ci-up`) | — |
| `10` | **loadtest** | `productsflow-loadtest` | — | `productsFlow/platform/full-stand-k6` | — | `k6` (`run --rm`) |

Итого в полном активном DEV-стенде (группы `01`–`08`): **8 независимых Compose-проектов**, **41 работающий контейнер** (`pf-*`), **0 суффиксов `-1`**, **0 `Exited`-контейнеров**.

---

## 3. Структура каталога `deploy/`

```text
deploy/
├── README.md                                   # этот документ
├── docker/
│   ├── groups/                                 # DEV и TEST (переключаются через .env / .env.test)
│   │   ├── 01-infra.compose.yml
│   │   ├── 02-observability.compose.yml
│   │   ├── 03-identity.compose.yml
│   │   ├── 04-catalog.compose.yml
│   │   ├── 05-order.compose.yml
│   │   ├── 06-inventory.compose.yml
│   │   ├── 07-support.compose.yml
│   │   ├── 08-storefront.compose.yml
│   │   ├── 09-ci.compose.yml
│   │   └── 10-loadtest.compose.yml
│   ├── prod/                                   # Hardened Production (read_only, cap_drop: ALL, limits, pull: always)
│   │   ├── 03-identity.prod.yml
│   │   ├── 04-catalog.prod.yml
│   │   ├── 05-order.prod.yml
│   │   ├── 06-inventory.prod.yml
│   │   ├── 07-support.prod.yml
│   │   ├── 08-storefront.prod.yml
│   │   └── 09-ci.prod.yml
│   └── scripts/
│       ├── stack.sh                            # Единый оркестратор групп (dev | test | prod)
│       └── bootstrap-group.sh                  # Автоудаляемые init и migrator задачи (--rm)
├── k8s/
│   ├── namespaces/
│   │   └── namespaces.yaml                     # Все 9 Namespace (productsflow-*) с метками group/tier
│   ├── network-policies/
│   │   └── cross-namespace-policies.yaml       # Zero-Trust матрица трафика между Namespace
│   ├── groups/
│   │   ├── infra/{kustomization.yaml,endpoints-configmap.yaml}
│   │   ├── observability/{kustomization.yaml,otel-collector.yaml}
│   │   ├── identity/kustomization.yaml         # Оборачивает backend/services/Identity/k8s/*
│   │   ├── catalog/kustomization.yaml          # Оборачивает backend/services/Catalog/k8s/*
│   │   ├── order/kustomization.yaml            # Оборачивает backend/services/Order/k8s/*
│   │   ├── inventory/kustomization.yaml        # Оборачивает backend/services/Inventory/k8s/*
│   │   ├── support/kustomization.yaml          # Оборачивает backend/services/Support/k8s/*
│   │   ├── storefront/{kustomization.yaml,deployment-storefront.yaml,service-storefront.yaml}
│   │   └── ci/{kustomization.yaml,jenkins.yaml}
│   ├── overlays/
│   │   ├── dev/kustomization.yaml
│   │   ├── test/kustomization.yaml
│   │   └── prod/kustomization.yaml
│   └── argocd/
│       ├── root-app-dev.yaml                   # App-of-Apps (автосинхронизация)
│       ├── root-app-prod.yaml                  # App-of-Apps (ручное подтверждение)
│       └── apps/productsflow-*.yaml            # 9 приложений с sync-wave 0..4 (Helm-чарты для 6 сервисов)
└── jenkins/
    ├── casc/
    │   └── jenkins.yaml                        # JCasC (админ, dark theme, запуск Job DSL)
    ├── dsl/
    │   └── seed_jobs.groovy                    # Создание папок productsFlow/{platform,infra,services}
    └── pipelines/
        ├── Jenkinsfile.group                   # Пайплайн одной группы (unit-тесты + build + migrate + up)
        ├── Jenkinsfile.platform-stand          # Эфемерный стенд TARGET_GROUPS + readiness + k6 SLO Gate + clean
        └── Jenkinsfile.k8s-deploy              # Групповой деплой в Kubernetes (Helm / Kustomize)
```

---

## 4. Ежедневные команды (Makefile и `stack.sh`)

### Валидация всех конфигураций
```bash
# Проверяет 31 YAML-манифест (K8s + Jenkins JCasC) + 10 DEV + 10 TEST + 7 PROD Compose-файлов
make env certs check-all
```

### DEV-стенд (`pf-*`, порты `:8080`, `:5001–5006`, PG `:5432–5438`)
```bash
# Вся платформа (8 активных групп в порядке зависимостей + --rm init/migrators)
make dev-up
make dev-up-apis                                   # только API без фоновых workers
make dev-ps                                        # статус по всем группам
make dev-down                                      # остановка всех групп (тома сохраняются)
make dev-clean                                     # полная очистка (контейнеры + тома + сеть)

# Выборочное управление группами (одной или списком через запятую)
make dev-up-group GROUP=catalog                    # поднять только Catalog (DB + MSSQL + migrate + API + workers)
make dev-up-group GROUP=infra,identity,catalog     # поднять минимальный срез под разработку Catalog
make dev-restart-group GROUP=catalog SVC=catalog-api
make dev-logs-group GROUP=catalog SVC=catalog-api
make dev-down-group GROUP=support

# Сборка образов и нагрузочный тест
make build                                         # последовательно собрать все группы (без OOM BuildKit)
make build-group GROUP=catalog                     # пересобрать только Catalog
make loadtest K6_SCRIPT=storefront.js K6_VUS=25 K6_DURATION=5m

# Локальный Jenkins с JCasC и папкой productsFlow/
make ci-up                                         # http://localhost:8090
make ci-down
```

### TEST-стенд (`pf-test-*`, смещённые порты `:18080`, `:15001–15006`, PG `:15432–15438`)
```bash
make test-up                                       # полный изолированный тестовый стенд (параллельно с DEV)
make test-up-group GROUP=infra,observability,identity,catalog,storefront
make test-load K6_SCRIPT=catalog.js K6_VUS=25 K6_DURATION=5m
make test-down                                     # остановка и полная очистка (-v)
```

### PROD-окружение (`pf-prod-*`, внешние управляемые БД)
```bash
make prod-check                                    # проверка .env.prod и всех 7 prod-групп
make prod-migrate                                  # все 5 миграторов (--rm)
make prod-migrate-group GROUP=catalog              # мигратор одной группы (--rm)
make prod-up                                       # запуск всех prod-групп (--pull always)
make prod-up-group GROUP=catalog                   # точечное обновление одной группы
make prod-up-ci                                    # prod-группы + Jenkins Controller за TLS proxy
make prod-down
```

### Kubernetes & ArgoCD
```bash
make k8s-check                                     # проверка синтаксиса YAML (+ kubectl kustomize при наличии kubectl)
make k8s-apply-group GROUP=catalog ENV=dev         # применить конкретную группу в productsflow-catalog

# Полное развёртывание через Kustomize:
kubectl apply -k deploy/k8s/overlays/dev           # или test / prod

# GitOps через ArgoCD App-of-Apps:
kubectl apply -f deploy/k8s/argocd/root-app-dev.yaml
kubectl apply -f deploy/k8s/argocd/root-app-prod.yaml
```

---

## 5. Результаты живой верификации (30.11.2026)

После миграции локального стенда с монолитного `docker-compose.dev.yml` на групповую схему (`make dev-up`) подтверждено:

1. **Конфигурации (`make check-all`):**
   - `31/31` YAML-манифест (`deploy/k8s/**/*.yaml` + `deploy/jenkins/casc/jenkins.yaml`) валидны;
   - `12/12` `kustomization.yaml` имеют 100% существующих путей к ресурсам (`missing: []`);
   - `10/10` DEV, `10/10` TEST и `7/7` PROD Compose-групп прошли `docker compose config -q` без ошибок.
2. **Изоляция групп в Docker (`docker compose ls`):**
   - Активны 8 отдельных проектов: `productsflow-infra` (`6`), `productsflow-observability` (`5`), `productsflow-identity` (`6`), `productsflow-catalog` (`7`), `productsflow-order` (`5`), `productsflow-inventory` (`6`), `productsflow-support` (`5`), `productsflow-storefront` (`1`) — всего **41 контейнер**.
   - Контейнеров с суффиксом `-1`: **0**.
   - Зависших `Exited`-контейнеров (от init/migrators): **0**.
3. **Работоспособность и наблюдаемость:**
   - Все 6 API (`:8080`, `:5001`–`:5005`) отвечают `HTTP 200` на `/health/live` и `/health/ready`;
   - Все 7 изолированных PostgreSQL 18 контейнеров (`pf-*-db`) в статусе `healthy`;
   - Сквозной запрос `Storefront → Catalog (gRPC)` `GET http://127.0.0.1:8080/api/ios/v1/catalog/products?limit=5` → `HTTP 200`;
   - Grafana (`:3000`) и Prometheus (`:9090`) отвечают `HTTP 200`, все **19/19** `.NET 10` хостов передают OTel-метрики в Prometheus через `pf-otel-collector`.
4. **Визуальный Jenkins (`productsflow-ci` / `pf-jenkins`, `http://localhost:8092/`):**
   - Установлены плагины `pipeline-graph-view`, `pipeline-stage-view`, `ansicolor`, `antisamy-markup-formatter` и `simple-theme-plugin`; через JCasC подключена компактная тема [`deploy/jenkins/theme/productsflow-theme.css`](jenkins/theme/productsflow-theme.css) (уменьшение 48px-иконок summary до 20px, оформление карточек и графа этапов).
   - Добавлен отдельный пошаговый пайплайн [`productsFlow/platform/k6-loadtest`](jenkins/pipelines/Jenkinsfile.k6-loadtest) (4 этапа: Preflight → Warmup → k6 → SLO Report с встроенным HTML KPI/Checks/Thresholds/Latency дашбордом через [`render-k6-card.jq`](jenkins/theme/render-k6-card.jq), автонормализацией `K6_DURATION` и ссылками на Grafana).
   - Лимит памяти контейнера `pf-jenkins` увеличен до **16 ГБ** (`16G`, JVM `-Xms512m -Xmx14g -XX:+UseG1GC`).
   - Контрольный прогон `#7` (`catalog.js`, `4 VUs × 5s`) завершён `SUCCESS` (`7/7` зелёных `PASS`, артефакт `k6-summary-7.json`).
