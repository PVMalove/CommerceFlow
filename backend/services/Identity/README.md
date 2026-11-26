# Микросервис Identity — Трёхзонная архитектура, 4 изолированных хоста, Keycloak и RabbitMQ-барьер Catalog

`Identity` отвечает за жизненный цикл учётных записей (`User`), аудит, согласованную двухфазную деактивацию (барьер записи `Catalog` + отзыв сессий `Keycloak`), согласованную реактивацию, административный provisioning/сверку привязок `identity_keycloak_links` и минимальный OIDC-профиль `GET /api/v1/users/me`.

- **Целевая СУБД:** PostgreSQL (`ProductsFlow.Persistence.Postgres` + `ProductsFlow.Identity.Persistence.Postgres`), 12 SQL-миграций (`001`–`012`, включая autocommit `CREATE [UNIQUE] INDEX CONCURRENTLY`), `FOR UPDATE SKIP LOCKED` + аренда (`lease_id`).
- **Брокер барьера Catalog:** RabbitMQ (`ProductsFlow.Messaging.RabbitMq`), маршруты `catalog.user-events` / `identity.catalog-barrier-events` с HMAC-подтверждением `OwnerBarrierProof`.
- **Платформа:** `.NET 10 LTS`, CQRS без `MediatR` (`Scrutor` 3-слойный конвейер `Logging → Metrics → Validation → Handler` + `Singleton` `FluentValidation` строго в `Identity.Application`), тонкие REPR Minimal API (`12 IEndpoint` без `FluentValidation` и без методов `Handle`, Zero-Alloc `AuthenticatedIdentityActor` через `BindAsync`), OpenTelemetry 1.21 (`OTLP gRPC` + Prometheus `/metrics`), Server GC + DATAS (`0x4B`).

> Общие правила платформы: [`backend/README.md`](../../README.md).
> Инфраструктурные памятки: [`k8s/README.md`](k8s/README.md), [`helm/README.md`](helm/README.md), [`ci/README.md`](ci/README.md), [`keycloak/README.md`](keycloak/README.md).

---

## 1. Трёхзонная структура `backend/services/Identity/`

```text
services/Identity/
├── README.md                                                     # Вы здесь
├── Dockerfile                                                    # Multi-stage сборка 4 образов хостов (--target)
├── keycloak/                                                     # Realm-конфигурация и инструкция по pf_user_id
├── k8s/                                                          # Манифесты Kubernetes (4 хоста, PreSync Job, PDB/HPA, NetworkPolicy)
├── helm/                                                         # Helm-чарт helm/identity/ + ArgoCD dev/prod
├── ci/                                                           # Jenkinsfile (4 Docker targets, Cobertura, Helm lint, GitOps)
├── src/
│   ├── Core/
│   │   ├── ProductsFlow.Identity.Domain/                         # Чистый домен (только Kernel.Domain; User, Email, RawPassword, UserId, OperationId, Smart Enum UserEventType)
│   │   └── ProductsFlow.Identity.Application/                    # 10 CQRS use cases, 10 Singleton FluentValidation, 3-слойный Scrutor, порты и Keycloak-абстракции
│   ├── Infrastructure/
│   │   ├── ProductsFlow.Identity.Persistence.Postgres/           # IdentityPostgresOptions (pool tuning), NpgsqlDataSource, readiness probe, Inject.cs
│   │   ├── ProductsFlow.Identity.Keycloak/                       # KeycloakAccountRevoker (Admin REST API), fail-closed UnconfiguredRevoker, Inject.cs
│   │   └── ProductsFlow.Identity.Infrastructure/                 # EF Core IdentityDbContext, репозитории, Outbox, Migrations 001–012, адаптеры портов, Jobs, Telemetry/SLO
│   └── Hosts/                                                    # 4 изолированных процесса (Bulkhead + строгое разделение секретов)
│       ├── ProductsFlow.Identity.Host.Api/                       # ASP.NET Core HTTP :8080 (12 тонких REPR IEndpoint, 2 OIDC-схемы, /health/*, /metrics; БЕЗ FluentValidation, RabbitMQ и Keycloak Admin)
│       ├── ProductsFlow.Identity.Host.Migrator/                  # K8s PreSync Job (--migrate, Workstation GC, трекер identity_schema_migrations, autocommit CONCURRENTLY)
│       ├── ProductsFlow.Identity.Host.OutboxWorker/              # PostgreSQL Outbox → RabbitMQ + Catalog barrier consumer (dotnet/runtime:10.0; БЕЗ Keycloak Admin)
│       └── ProductsFlow.Identity.Host.KeycloakWorker/            # Keycloak Admin REST (Revocation → Reactivation → Reconciliation) (dotnet/runtime:10.0; БЕЗ RabbitMQ)
└── tests/
    ├── ProductsFlow.Identity.Domain.Tests/                       # Unit-тесты агрегата User, VO и Smart Enum UserEventType
    ├── ProductsFlow.Identity.Application.Tests/                  # Тесты 3-слойного Scrutor, Singleton FluentValidation и всех 10 CQRS-сценариев
    └── ProductsFlow.Identity.Infrastructure.Tests/               # Architecture Guardrails, Kestrel HTTP loopback, Migrator CLI, Keycloak fail-closed, Ops/Helm/CI
```

---

## 2. Контракт деактивации, реактивации и сверки

1. `PATCH /api/v1/users/{userId}/deactivate` проверяет активного администратора в PostgreSQL и одной транзакцией фиксирует `is_active = false`, `pending_deactivation_id`, аудит и `user.deactivation_requested.v1`. Возвращает `202 Accepted` и `Location`.
2. `Host.OutboxWorker` направляет запрос в durable-очередь `catalog.user-events`. Catalog атомарно обновляет `owner_read_model` и отправляет подписанное `catalog.owner_write_barrier_committed.v1` в `identity.catalog-barrier-events`. `Host.OutboxWorker` проверяет HMAC (`OwnerBarrierProof`) и фиксирует `catalog_committed_at`.
3. `Host.KeycloakWorker` независимо берёт доверенную пару `(issuer, subject)` из `identity_keycloak_links`, проверяет защищённый `pf_user_id` через Admin REST, отключает профиль и отзывает online/offline-сессии, затем фиксирует `keycloak_revoked_at`.
4. Последнее из двух подтверждений завершает операцию и одной транзакцией записывает финальное `user.deactivated.v1` и аудит.
5. `PATCH /api/v1/users/{userId}/activate` запускает согласованную реактивацию: `Host.KeycloakWorker` включает профиль (`enabled=true`) с учётом grace-window после ретраев отзыва, затем доменный профиль становится активным и публикуется `user.activated.v1`.

---

## 3. HTTP API и разделение OIDC-аудиторий

| Запрос | Успешный ответ |
| --- | --- |
| `PATCH /api/v1/users/{userId}/deactivate` | `202 Accepted`, `operation_id`, `status: pending`, `Location`, `Cache-Control: no-store`. |
| `GET /api/v1/users/{userId}/deactivation-operations/{operationId}` | `200 OK` (`pending`/`completed`, `requested_at`, `catalog_committed_at`, `keycloak_revoked_at`, `keycloak_failure`, `completed_at`). |
| `PATCH /api/v1/users/{userId}/activate` | `202 Accepted`, `operation_id`, `status: pending`, `Location`. |
| `GET /api/v1/users/{userId}/reactivation-operations/{operationId}` | `200 OK` (`pending`/`completed`, `requested_at`, `keycloak_enabled_at`, `keycloak_failure`, `completed_at`). |
| `PUT /api/v1/users/{userId}/keycloak-link` | `201 Created` (или `200 OK` при идемпотентном повторе) с привязкой и `reconciliation_id`. |
| `GET /api/v1/users/{userId}/keycloak-link` | `200 OK` с сохранённой привязкой и `verified_at`. |
| `POST /api/v1/users/{userId}/keycloak-reconciliations` | `202 Accepted` и `Location` для одиночной сверки. |
| `GET /api/v1/users/{userId}/keycloak-reconciliations/{reconciliationId}` | `200 OK` (`pending`/`completed`, `outcome`, `keycloak_failure`, `requested_at`, `completed_at`). |
| `POST /api/v1/keycloak/reconciliations/historical-deactivations` | `202 Accepted` с `enqueued_count` и `reconciliation_ids` (`limit` 1..500, по умолчанию 100). |
| `GET /api/v1/users/me` | `200 OK` с минимальным профилем `id`, `role`, `is_active` (`aud = identity-profile`, доверенный `azp`). |
| `GET /health/live`, `GET /health/ready`, `GET /metrics` | Пробы Kubernetes и кластерно-внутренний Prometheus (не публикуются через Ingress). |

---

## 4. Строгое разделение секретов между 4 хостами

| Хост | Базовый образ | Секреты |
| --- | --- | --- |
| `identity-migrator` | `dotnet/runtime:10.0` (`DOTNET_gcServer=0`) | `identity-db-migrator-secret` (DDL) |
| `identity-api` | `dotnet/aspnet:10.0` | `identity-db-secret` (DML), `Keycloak__Authority` (public JWKS only) |
| `identity-outbox-worker` | `dotnet/runtime:10.0` | `identity-db-secret`, `identity-rabbitmq-secret`, `RabbitMq__DeactivationProofKey` |
| `identity-keycloak-worker` | `dotnet/runtime:10.0` | `identity-db-secret`, `Keycloak__Authority`, `Keycloak__RevocationClientSecret` |

---

## 5. Локальный запуск и проверка

```bash
# 1. Применить SQL-миграции 001–012 (включая autocommit CONCURRENTLY)
dotnet run --project backend/services/Identity/src/Hosts/ProductsFlow.Identity.Host.Migrator -- --migrate

# 2. Запустить HTTP API (:8080)
dotnet run --project backend/services/Identity/src/Hosts/ProductsFlow.Identity.Host.Api

# 3. Запустить воркер Outbox -> RabbitMQ и барьера Catalog
dotnet run --project backend/services/Identity/src/Hosts/ProductsFlow.Identity.Host.OutboxWorker

# 4. Запустить воркер Keycloak Admin REST (Revocation / Reactivation / Reconciliation)
dotnet run --project backend/services/Identity/src/Hosts/ProductsFlow.Identity.Host.KeycloakWorker

# 5. Сборка и юнит-/архитектурные тесты Identity
dotnet test backend/services/Identity/tests/ProductsFlow.Identity.Domain.Tests -c Release
dotnet test backend/services/Identity/tests/ProductsFlow.Identity.Application.Tests -c Release
dotnet test backend/services/Identity/tests/ProductsFlow.Identity.Infrastructure.Tests -c Release

# 6. Интеграционные тесты с Testcontainers (PostgreSQL + RabbitMQ + Keycloak)
dotnet test backend/tests/ProductsFlow.Infrastructure.IntegrationTests -c Release --filter 'FullyQualifiedName~Identity|FullyQualifiedName~Keycloak'
```
