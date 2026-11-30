# Микросервис Inventory — Полиглотный CQRS (PostgreSQL + MongoDB + Apache Kafka) и 5 хостов

`Inventory` управляет складскими остатками товаров (`Inventory`) и временными резервами заказов (`Reservation`), участвует в распределённой саге с `Order` и реализует **полиглотное разделение баз данных по модели CQRS**:

- **Write DB (Source of Truth) — PostgreSQL:** ACID-транзакции, `CHECK (reserved <= quantity)`, `FOR UPDATE` / `SKIP LOCKED`, `inventory_audit_log`, `outbox_messages`, схема `inventory_inbox`.
- **Read DB (Read-Model) — MongoDB (`MongoDB.Driver 3.14.1`):** денормализованные документные проекции остатков (`inventory_stock_views`) и карточек резервов со встроенными `lines` (`inventory_reservation_views`), обновляемые идемпотентным watermark-upsert (`projection_version < incoming`).
- **Брокер доменных событий — Apache Kafka (`Confluent.Kafka 2.16.0` поверх общей [`libs/ProductsFlow.Messaging.Kafka`](../../libs/ProductsFlow.Messaging.Kafka/README.md)):** публикация `productsflow.inventory.events.v1` из PostgreSQL Outbox, асинхронная проекция в MongoDB и изоляция poison-pill в `productsflow.inventory.events.v1.dlq.v1`, при сохранении переходного контура MassTransit/RabbitMQ (`inventory-order-saga`) в `Inventory.Sagas`.
- **Платформа:** `.NET 10 LTS`, CQRS без `MediatR` (`Scrutor` + `FluentValidation`), Minimal API REPR (`IEndpoint`), OpenTelemetry 1.21 (`OTLP gRPC` + Prometheus `/metrics`), Server GC + DATAS (`0x4B`).

> Общие правила платформы: [`backend/README.md`](../../README.md).
> Инфраструктурные и CI/CD памятки: [`k8s/README.md`](k8s/README.md), [`helm/README.md`](helm/README.md), [`ci/README.md`](ci/README.md).

---

## 1. Трёхзонная структура `backend/services/Inventory/`

```text
services/Inventory/
├── README.md                                                    # Вы здесь
├── Dockerfile                                                   # Multi-stage сборка 5 образов хостов (--target)
├── docker-compose.inventory.yml                                 # Локальный Apache Kafka (KRaft) + MongoDB 8.0
├── k8s/                                                         # Манифесты Kubernetes (5 хостов, Service/Ingress, PDB/HPA)
├── helm/                                                        # Helm-чарт helm/inventory/ (PreSync Job миграций)
├── ci/                                                          # Jenkinsfile (5 Docker targets, Cobertura, Helm lint)
├── src/
│   ├── Core/
│   │   ├── ProductsFlow.Inventory.Domain/                       # Чистый домен (Entity<TId>, 7 VO, Smart Enum InventoryEventType, 0 UtcNow)
│   │   └── ProductsFlow.Inventory.Application/                  # 7 CQRS use cases, 7 Singleton FluentValidation, 3-слойный Scrutor
│   ├── Infrastructure/
│   │   ├── ProductsFlow.Inventory.Persistence.Postgres/         # NpgsqlDataSource pool tuning, PostgresOutboxFactory, readiness probe
│   │   ├── ProductsFlow.Inventory.ReadModel.MongoDb/            # MongoDB.Driver 3.14.1, watermark-upsert, индексы, readiness ping, OTel
│   │   ├── ProductsFlow.Inventory.Messaging.Kafka/              # Продюсер, Outbox-транспорт и DLQ-процессор поверх libs/ProductsFlow.Messaging.Kafka
│   │   ├── ProductsFlow.Inventory.Infrastructure/               # EF Core InventoryDbContext, репозитории, 001_initial.sql, savepoints
│   │   └── ProductsFlow.Inventory.Sagas/                        # MassTransit InventoryOrderSagaConsumer + InventoryInboxDbContext
│   └── Hosts/                                                   # 5 изолированных процессов (Bulkhead Pattern)
│       ├── ProductsFlow.Inventory.Host.Api/                     # HTTP :8080 (6 тонких REPR IEndpoint, BindAsync Auth, /metrics; валидация в Application)
│       ├── ProductsFlow.Inventory.Host.Migrator/                # K8s PreSync Job (--migrate + --bootstrap-readmodel, Workstation GC)
│       ├── ProductsFlow.Inventory.Host.SagaWorker/              # MassTransit consumer + фоновый TTL-sweep просроченных резервов
│       ├── ProductsFlow.Inventory.Host.OutboxWorker/            # PostgreSQL Outbox (FOR UPDATE SKIP LOCKED) → Kafka (backoff до 5 мин)
│       └── ProductsFlow.Inventory.Host.ReadModelWorker/         # Kafka → MongoDB Read-Model (ручной StoreOffset/Commit, DLQ, Close())
└── tests/
    ├── ProductsFlow.Inventory.Domain.Tests/                     # Unit-тесты агрегатов, 7 VO, Smart Enum, политик
    ├── ProductsFlow.Inventory.Application.Tests/                # Тесты 3-слойного Scrutor, Singleton FluentValidation и 7 CQRS-сценариев
    └── ProductsFlow.Inventory.Infrastructure.Tests/             # Architecture Guardrails, Kestrel HTTP, Mongo/Kafka/Hosts, Ops/OTel
```

---

## 2. Ключевые архитектурные решения

- **Строгие границы слоёв (`InventoryArchitectureTests`):** `Inventory.Domain` зависит только от `Kernel.Domain` (0 `UtcNow`, 0 `CancellationToken ct`); 4 не-веб хоста (`Migrator`, `SagaWorker`, `OutboxWorker`, `ReadModelWorker`) используют `Observability.Core` без `Microsoft.AspNetCore`; `Host.ReadModelWorker` изолирован от PostgreSQL Write DB и MassTransit.
- **Тонкие REPR-эндпоинты и валидация в `Inventory.Application`:** `Host.Api` не зависит от `FluentValidation`, не содержит `*RequestValidator` и не объявляет методы `Handle` на `IEndpoint`. Вся валидация выполняется в 3-слойном конвейере `Scrutor` (`Logging → Metrics → Validation → Handler`) поверх `Singleton IValidator<T>` в `Inventory.Application` (`400 Bad Request`; транспортные ошибки привязки JSON/GUID возвращают `422`).

---

## 3. Локальный запуск и проверка

[Практикум по партиционированию и шардированию PostgreSQL и MongoDB](../../../docs/education/10-inventory-sharding-and-partitioning.md) содержит запуск отдельного стенда и проверки распределения.

```bash
# 0. Поднять локальный Apache Kafka (KRaft) + MongoDB 8.0
docker compose -f backend/services/Inventory/docker-compose.inventory.yml up -d

# 1. Применить миграции PostgreSQL (001_initial.sql, 002_partition_inventory.sql, 003_highload_versions_and_autovacuum.sql и inventory_inbox) и создать индексы MongoDB
dotnet run --project backend/services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.Migrator -- --migrate --bootstrap-readmodel

# 2. Запустить HTTP API (:8080, /api/v1/inventory/*, /health/live, /health/ready, /metrics)
dotnet run --project backend/services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.Api

# 3. Запустить воркер саги MassTransit и фонового TTL-освобождения резервов
dotnet run --project backend/services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.SagaWorker

# 4. Запустить воркер ретрансляции PostgreSQL Outbox -> Apache Kafka
dotnet run --project backend/services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.OutboxWorker

# 5. Запустить воркер проекций Apache Kafka -> MongoDB Read-Model
dotnet run --project backend/services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.ReadModelWorker
```

---

## 4. Нагрузочная готовность (`docs/architecture/inventory-highload-spec.md`)

- **Закрыт разрыв проекции остатков и введены монотонные версии:** `inventory` и `reservations` ведут `version bigint`; `PostgresInventoryRepository` атомарно пишет полный снимок `(quantity, reserved, projection_version)` в `outbox_messages` на `CreateZero`, `Adjust`, `Reserve` и `Release`; `MongoInventoryReadModelStore` при `E11000` перечитывает версию и повторяет условный upsert, если входящая версия новее.
- **Outbox, Kafka DLQ и PostgreSQL 18 autovacuum:** добавлены `InventoryOutboxMetrics`, частичная фиксация подтверждённого префикса пакета Outbox, разделение poison-pill (`InventoryInvalidPayloadException` → `.dlq.v1`) vs transient error в `InventoryKafkaEventProcessor`, обратимая миграция `003_highload_versions_and_autovacuum.sql` (`fillfactor=80` для `inventory_p0..p7`, per-table autovacuum, фильтрованные индексы retention) и `EF Core=Warning` в Helm/Compose.
- **MongoDB durability/freshness, Saga-метрики и шардирование:** `writeConcern: majority` + `ReadPreference` с ограниченной устарелостью, заголовки `X-Inventory-Projection-Version` / `X-Inventory-Projection-Age-Ms` и опциональный `503` при нарушении бюджета свежести (`10s`), `InventorySagaMetrics` и детерминированный `InventoryShardRouter` с fencing старого writer и детекцией межшардовых заказов.
- **Тесты и k6:** `50/50` юнит-тестов Inventory (включая `InventoryHighloadSpecTests`) и обновлённый [`backend/loadtests/k6/inventory.js`](../../loadtests/k6/inventory.js) с проверкой инварианта `0 <= reserved <= quantity`, профилем горячего SKU и контрольной когортой `404`.
