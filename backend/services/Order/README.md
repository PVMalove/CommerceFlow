# Микросервис Order — Архитектура, Сага и Карта проектов

`Order` управляет серверной корзиной, оформлением заказа (`Checkout`) и выступает **оркестратором распределённой саги** (координирует `Catalog`, `Inventory` и `Payment`). Целевая СУБД сервиса — **PostgreSQL** (`ProductsFlow.Persistence.Postgres`), целевой брокер доменных событий и интеграции — **Apache Kafka** (на Шаге 0 заложен структурный каркас `Order.Messaging.Kafka` и `Host.OutboxWorker`, при сохранении текущего MassTransit/RabbitMQ-контура `Order.Sagas`).

> Общие правила платформы: [`backend/README.md`](../../README.md).
> Инфраструктурные и CI/CD памятки: [`k8s/README.md`](k8s/README.md), [`helm/README.md`](helm/README.md), [`ci/README.md`](ci/README.md).

---

## 1. Трёхзонная структура `backend/services/Order/`

```text
services/Order/
├── README.md                                          # Вы здесь
├── Dockerfile                                         # Multi-stage сборка 4 образов хостов (--target)
├── k8s/                                               # Манифесты Kubernetes (Deployment/Service/Ingress/Job/PDB/HPA/NetworkPolicy)
├── helm/                                              # Helm-чарт helm/order/ + ArgoCD dev/prod (PreSync миграции)
├── ci/                                                # Jenkinsfile (4 Docker targets, Cobertura coverage, Helm lint)
├── src/
│   ├── Core/
│   │   ├── ProductsFlow.Order.Domain/                 # Чистый домен (только ProductsFlow.Kernel.Domain)
│   │   └── ProductsFlow.Order.Application/            # Прикладные сценарии (CheckoutCommandHandler + Inject.cs; 0 ссылок на Infrastructure)
│   ├── Infrastructure/
│   │   ├── ProductsFlow.Order.Persistence.Postgres/   # Параметры PostgreSQL, readiness probe, Inject.cs
│   │   ├── ProductsFlow.Order.CatalogClient/          # Типизированный HTTP-клиент к Catalog (SocketsHttpHandler) + Inject.cs
│   │   ├── ProductsFlow.Order.Messaging.Kafka/        # Целевой каркас Apache Kafka (OrderKafkaTopics, OrderKafkaEnvelope, IOrderEventProducer)
│   │   ├── ProductsFlow.Order.Infrastructure/         # EF Core OrderDbContext, репозитории, SQL-миграция 001_initial.sql, MassTransit checkout tx
│   │   └── ProductsFlow.Order.Sagas/                  # MassTransit OrderSagaStateMachine, схема order_saga, OrderSagaTimeoutWorker
│   └── Hosts/                                         # 4 изолированных процесса (отдельные ThreadPool, GC и HPA)
│       ├── ProductsFlow.Order.Host.Api/               # ASP.NET Core HTTP :8080 (IEndpoint + Scrutor + OTel + /metrics + /health/*)
│       ├── ProductsFlow.Order.Host.Migrator/          # K8s PreSync Job (--migrate: 001_initial.sql + EF Core order_saga, Workstation GC)
│       ├── ProductsFlow.Order.Host.SagaWorker/        # Выделенный процесс оркестратора саги и диспетчера таймаутов (dotnet/runtime:10.0)
│       └── ProductsFlow.Order.Host.OutboxWorker/      # Выделенный процесс чтения outbox_messages (FOR UPDATE SKIP LOCKED) → Apache Kafka
└── tests/
    ├── ProductsFlow.Order.Domain.Tests/               # Unit-тесты домена Order и Cart
    ├── ProductsFlow.Order.Application.Tests/          # Unit- и DI-тесты прикладного слоя
    └── ProductsFlow.Order.Infrastructure.Tests/       # Тесты адаптеров + OrderArchitectureTests (границы сборок, ValidateOnBuild 4 хостов)
```

Внешние wire-контракты саги (`StartOrderSaga`, `OrderInventoryCommand`, `OrderSagaCommand`, `OrderSagaFinished` и др.) остаются в общей библиотеке [`backend/libs/ProductsFlow.Order.Contracts/`](../../libs/ProductsFlow.Order.Contracts/).

---

## 2. Жёсткие правила зависимостей (проверяются `OrderArchitectureTests`)

1. **`Order.Domain`** ссылается **только** на `ProductsFlow.Kernel.Domain` (0 ссылок на EF Core, Npgsql, MassTransit, RabbitMQ, Kafka, ASP.NET Core, JSON и DI).
2. **`Order.Application`** ссылается на `Order.Domain`, `Kernel.Platform` и `Order.Contracts` — **никогда** на `Infrastructure.*` или `Hosts/*`.
3. **Не-веб хосты (`Host.Migrator`, `Host.SagaWorker`, `Host.OutboxWorker`)** используют минимальный `ProductsFlow.Observability.Core` без `Microsoft.AspNetCore.App` и запускаются на образе `mcr.microsoft.com/dotnet/runtime:10.0`.
4. **`Host.OutboxWorker`** изолирован от `MassTransit` и `RabbitMQ` (Bulkhead Pattern): отвечает только за ретрансляцию PostgreSQL Outbox → Apache Kafka.
5. **DDL-миграции** полностью вынесены в одноразовый K8s Job `Host.Migrator` (`--migrate`); `Host.Api` и воркеры никогда не запускают миграции на старте.

---

## 3. Оркестрация саги и целевая модель Apache Kafka

### Жизненный цикл саги (`Order.Sagas`)
Процесс: **резервирование товаров (`Inventory`) → авторизация суммы (`Payment`) → выделение товаров (`Inventory`) → списание (`Payment`)**.
- Отказ авторизации, отмена до списания или таймаут запускают компенсацию (освобождение резерва + отмена известной авторизации; завершение требует обоих подтверждений).
- Неизвестный результат списания запускает сверку с PSP; компенсация разрешена только после подтверждённого отсутствия списания.
- Состояние саги, consumer inbox и bus outbox сохраняются атомарно в PostgreSQL (схема `order_saga`, pessimistic locking); дедлайны обрабатываются через `FOR UPDATE SKIP LOCKED`.
- Завершённые саги сохраняются для поздних ответов (`CompensationVersion` защищает от старых подтверждений).

### Целевая топология Apache Kafka (`Order.Messaging.Kafka`)
На Шаге 0 зафиксированы имена топиков и контракты огибающей (`OrderKafkaEnvelope`), а реальный клиент `Confluent.Kafka` подключается на следующих шагах:
- **`productsflow.order.events.v1`** — доменные события заказов; ключ партиционирования = `OrderId` (строгий порядок событий по одному заказу внутри партиции).
- **`productsflow.order.saga.commands.v1`** — команды оркестратора участникам саги; ключ партиционирования = `OrderId`.
- **`productsflow.order.saga.replies.v1`** — ответы участников саги для consumer group `order-saga-orchestrator`.
- Доставка **at-least-once** через PostgreSQL Transactional Outbox (`FOR UPDATE SKIP LOCKED`) + `enable.idempotence = true` на продюсере + дедупликация по `IdempotencyKey` / `ProcessedMessages` на стороне потребителя.

---

## 4. Локальный запуск хостов

```bash
# 1. Применить миграции основной БД (001_initial.sql) и схемы order_saga
dotnet run --project backend/services/Order/src/Hosts/ProductsFlow.Order.Host.Migrator -- --migrate

# 2. Запустить HTTP API (:8080, /health/live, /health/ready, /metrics)
dotnet run --project backend/services/Order/src/Hosts/ProductsFlow.Order.Host.Api

# 3. Запустить воркер оркестратора саги (MassTransit + таймеры)
dotnet run --project backend/services/Order/src/Hosts/ProductsFlow.Order.Host.SagaWorker

# 4. Запустить воркер ретрансляции PostgreSQL Outbox -> Apache Kafka
dotnet run --project backend/services/Order/src/Hosts/ProductsFlow.Order.Host.OutboxWorker
```

### Основные переменные окружения

| Секция | Ключевые переменные | Где используется |
| --- | --- | --- |
| `OrderPostgres` | `ConnectionString`, `CommandTimeoutSeconds` | `Host.Api`, `Host.Migrator`, `Host.OutboxWorker` |
| `OrderMigrator` | `SagaConnectionString`, `InitialScriptPath` | `Host.Migrator` |
| `OrderCatalogClient` | `BaseAddress`, `TimeoutSeconds`, `PooledConnectionLifetimeSeconds` | `Host.Api` |
| `OrderKafka` | `BootstrapServers`, `ClientId`, `ConsumerGroupId`, `EnableIdempotence` | `Host.Api`, `Host.OutboxWorker` |
| `OrderOutboxWorker` | `Enabled`, `BatchSize`, `PollIntervalMilliseconds` | `Host.OutboxWorker` |
| `OrderSagaWorker` | `ConnectionString`, `RabbitMqAddress`, `RabbitMqUsername`, `RabbitMqPassword`, `OperationTimeoutSeconds` | `Host.SagaWorker` |
| `OrderApi` / `Keycloak` | `HttpPort`, `AllowLegacyIdentityTokens`, `Keycloak__Authority`, `Keycloak__OrderAudience` | `Host.Api` |
| `Observability` / `OTEL_*` | `OTEL_EXPORTER_OTLP_ENDPOINT`, `Observability__ShutdownTimeoutSeconds`, `Observability__PrometheusEnabled` | Все 4 хоста |
