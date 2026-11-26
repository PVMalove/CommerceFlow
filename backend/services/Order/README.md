# Микросервис Order — Архитектура, Сага, Apache Kafka и Эксплуатация

`Order` управляет серверной корзиной, оформлением заказа (`Checkout`) и выступает **оркестратором распределённой саги** (координирует `Catalog`, `Inventory` и `Payment`).

- **Целевая СУБД:** PostgreSQL (`ProductsFlow.Persistence.Postgres`, state-based модель агрегатов `Order` и `Cart` + схема `order_saga` + таблица `outbox_messages`).
- **Целевой брокер событий и ответов саги:** Apache Kafka (`Confluent.Kafka 2.16.0` через общую библиотеку [`ProductsFlow.Messaging.Kafka`](../../libs/ProductsFlow.Messaging.Kafka/) + доменный адаптер `ProductsFlow.Order.Messaging.Kafka` + Transactional Outbox в `Host.OutboxWorker`), при сохранении переходного контура MassTransit/RabbitMQ в `Order.Sagas`.
- **Платформа:** `.NET 10 LTS`, CQRS без `MediatR` (`Scrutor` + `FluentValidation`), Minimal API REPR (`IEndpoint`), OpenTelemetry 1.21 (`OTLP gRPC` + Prometheus `/metrics`), Server GC + DATAS (`0x4B`).

> Общие правила платформы: [`backend/README.md`](../../README.md).
> Инфраструктурные и CI/CD памятки: [`k8s/README.md`](k8s/README.md), [`helm/README.md`](helm/README.md), [`ci/README.md`](ci/README.md).

---

## 1. Трёхзонная структура `backend/services/Order/`

```text
services/Order/
├── README.md                                          # Вы здесь
├── Dockerfile                                         # Multi-stage сборка 4 образов хостов (--target)
├── docker-compose.kafka.yml                           # Локальный Apache Kafka (KRaft, без ZooKeeper) + авто-создание 4 топиков
├── k8s/                                               # Манифесты Kubernetes (Deployment/Service/Ingress/Job/PDB/HPA/NetworkPolicy)
├── helm/                                              # Helm-чарт helm/order/ + ArgoCD dev/prod (PreSync миграции)
├── ci/                                                # Jenkinsfile (4 Docker targets, Cobertura coverage, Helm lint, GitOps)
├── src/
│   ├── Core/
│   │   ├── ProductsFlow.Order.Domain/                 # Чистый домен (только ProductsFlow.Kernel.Domain; 9 VO, Smart Enums, политики)
│   │   └── ProductsFlow.Order.Application/            # 12 CQRS use cases (4 среза), 12 Singleton FluentValidation, 3-слойный Scrutor
│   ├── Infrastructure/
│   │   ├── ProductsFlow.Order.Persistence.Postgres/   # Npgsql pool tuning, OrderPostgresOptions, readiness probe, Inject.cs
│   │   ├── ProductsFlow.Order.CatalogClient/          # Типизированный HTTP-клиент к Catalog (SocketsHttpHandler) + Inject.cs
│   │   ├── ProductsFlow.Order.Messaging.Kafka/        # Адаптер Order поверх общей libs/ProductsFlow.Messaging.Kafka (топики, DLQ, OTel)
│   │   ├── ProductsFlow.Order.Infrastructure/         # EF Core OrderDbContext, репозитории, SQL 001_initial.sql, OutboxWorker
│   │   └── ProductsFlow.Order.Sagas/                  # MassTransit OrderSagaStateMachine, схема order_saga, OrderSagaTimeoutWorker
│   └── Hosts/                                         # 4 изолированных процесса (отдельные ThreadPool, GC и HPA)
│       ├── ProductsFlow.Order.Host.Api/               # ASP.NET Core HTTP :8080 (9 REPR IEndpoint, BindAsync, /metrics, /health/*)
│       ├── ProductsFlow.Order.Host.Migrator/          # K8s PreSync Job (--migrate: 001_initial.sql + order_saga, Workstation GC)
│       ├── ProductsFlow.Order.Host.SagaWorker/        # Выделенный процесс саги, таймаутов и опционального Kafka Reply Consumer
│       └── ProductsFlow.Order.Host.OutboxWorker/      # Выделенный процесс PostgreSQL Outbox (FOR UPDATE SKIP LOCKED) → Apache Kafka
└── tests/
    ├── ProductsFlow.Order.Domain.Tests/               # Unit-тесты агрегатов Order/Cart, VO, Smart Enums, CheckoutFingerprint
    ├── ProductsFlow.Order.Application.Tests/          # Unit-тесты 3-слойного Scrutor-конвейера, валидаторов и 12 CQRS-сценариев
    └── ProductsFlow.Order.Infrastructure.Tests/       # Архитектурные тесты, HTTP loopback Kestrel, Kafka-адаптер, Хосты, Ops/OTel
```

Внешние wire-контракты саги (`StartOrderSaga`, `OrderInventoryCommand`, `OrderSagaCommand`, `OrderSagaFinished` и др.) находятся в общей библиотеке [`backend/libs/ProductsFlow.Order.Contracts/`](../../libs/ProductsFlow.Order.Contracts/).

---

## 2. Ключевые архитектурные решения

1. **Строгие границы слоёв (проверяются `OrderArchitectureTests`):**
   - `Order.Domain` ссылается **только** на `ProductsFlow.Kernel.Domain` (0 ссылок на EF Core, Npgsql, Kafka, MassTransit, ASP.NET Core, JSON и DI). Время передаётся явно (`DateTimeOffset occurredAtUtc`), никаких скрытых вызовов `DateTimeOffset.UtcNow`.
   - `Order.Application` ссылается на `Order.Domain`, `Kernel.Platform` и `Order.Contracts` — **никогда** на `Infrastructure.*` или `Hosts/*`.
   - `Host.Migrator`, `Host.SagaWorker` и `Host.OutboxWorker` работают на минимальном `mcr.microsoft.com/dotnet/runtime:10.0` и `ProductsFlow.Observability.Core` без `Microsoft.AspNetCore.App`.
   - `Host.OutboxWorker` полностью изолирован от `MassTransit` и `RabbitMQ` (Bulkhead Pattern).
2. **State-Based Domain (`Order.Domain`):**
   - Агрегаты `Order` и `Cart` на базе `CSharpFunctionalExtensions.Entity<TId>`; 9 `readonly record struct` Value Objects (`OrderId`, `CartId`, `CustomerId`, `OrderLineId`, `CartLineId`, `ProductId`, `PaymentAuthorizationId`, `LineQuantity`, `Money` в `decimal` с `MidpointRounding.AwayFromZero`).
   - 5 обычных `enum` + 2 Smart Enums (`OrderFailureReason`, `OrderEventType` на базе `Enumeration` с `FrozenDictionary`).
   - Zero-JSON детерминированный `CheckoutFingerprint` (потоковый SHA-256), сервисы `OrderPricingService` и `OrderSagaTransitionPolicy`, Kafka-ready событие `OrderCompleted`.
3. **CQRS без `MediatR` (`Order.Application`):**
   - 12 сценариев в 4 срезах: `Checkout` (1), `Cart` (4), `Orders` (3), `Sagas` (4) + 12 `Singleton` `FluentValidation`-валидаторов (`MustBeValueObject` / `WithDomainError`).
   - 3-слойный конвейер декораторов `Scrutor`: `Logging` (`[LoggerMessage]`) → `Metrics` (`OrderApplicationMetrics`, `Meter` + `TagList`) → `Validation` → `Handler`.
4. **REPR Minimal API (`Order.Host.Api`):**
   - 9 модульных `IEndpoint` (`Cart`, `Checkout`, `Orders`, `/health/live`, `/health/ready`) + `/metrics` (условно, когда зарегистрирован `MeterProvider`; не проксируется через `Ingress`).
   - Zero-alloc `AuthenticatedOrderActor` через `BindAsync` и `HttpContext.Features` (0 `IHttpContextAccessor`).
   - `WithRequestValidation<TRequest>()` через `AddEndpointFilterFactory` (индекс аргумента и `Singleton IValidator<TRequest>` кешируются 1 раз при старте — O(1) на запрос).
   - Единая JSON-сериализация `snake_case` + `JsonStringEnumConverter(SnakeCaseLower)`.

---

## 3. Оркестрация саги и Apache Kafka

### Жизненный цикл саги (`Order.Sagas` + `Order.Application.Sagas`)
Процесс: **резервирование товаров (`Inventory`) → авторизация суммы (`Payment`) → выделение товаров (`Inventory`) → списание (`Payment`)**.
- Отказ авторизации, отмена до Pivot-точки (`PaymentAuthorized`/`StockCommitted`) или таймаут запускают компенсацию (освобождение резерва + отмена известной авторизации).
- Неизвестный результат списания переводит заказ в сверку с PSP; компенсация разрешена только после подтверждённого отсутствия списания.
- Состояние саги, consumer inbox и bus outbox сохраняются атомарно в PostgreSQL (схема `order_saga`, pessimistic locking); дедлайны обрабатываются через `FOR UPDATE SKIP LOCKED`.

### Топология Apache Kafka (`ProductsFlow.Order.Messaging.Kafka`, `Confluent.Kafka 2.16.0`)
| Топик | Партиционирование | Назначение |
| --- | --- | --- |
| `productsflow.order.events.v1` | `OrderId` | Доменные события заказов (`order.completed.v1`, др.) |
| `productsflow.order.saga.commands.v1` | `OrderId` | Команды оркестратора участникам саги |
| `productsflow.order.saga.replies.v1` | `OrderId` | Ответы участников саги (`order-saga-orchestrator`) |
| `productsflow.order.saga.replies.dlq.v1` | `OrderId` / `messageKey` | Poison-pill / невалидные сообщения после разбора |

Гарантии и настройки брокера:
- **Producer:** `Acks.All`, `EnableIdempotence = true`, `MaxInFlight = 5`, `CompressionType.Lz4`, ленивая инициализация + `Flush(5s)` при остановке, W3C `traceparent` в заголовках, `OrderKafkaOutboxTransport` с детерминированным SHA-256 `EventId`.
- **Consumer (`OrderKafkaSagaReplyWorker`):** `EnableAutoCommit = false`, `EnableAutoOffsetStore = false`, `PartitionAssignmentStrategy.CooperativeSticky`, `IsolationLevel.ReadCommitted`, ручные `StoreOffset` + `Commit` после успешной обработки или отправки poison-pill в `.dlq.v1`, явный `consumer.Close()` на graceful shutdown.
- **Outbox Worker (`OrderOutboxWorker`):** `FOR UPDATE SKIP LOCKED`, экспоненциальный backoff с jitter, `ShutdownTimeout = 25s`.

---

## 4. Локальный запуск, Kafka KRaft и проверка

```bash
# 0. Поднять локальный Apache Kafka (KRaft, без ZooKeeper) с 4 топиками
docker compose -f backend/services/Order/docker-compose.kafka.yml up -d

# 1. Применить миграции основной БД (001_initial.sql) и схемы order_saga
dotnet run --project backend/services/Order/src/Hosts/ProductsFlow.Order.Host.Migrator -- --migrate

# 2. Запустить HTTP API (:8080, /health/live, /health/ready, /metrics)
dotnet run --project backend/services/Order/src/Hosts/ProductsFlow.Order.Host.Api

# 3. Запустить воркер оркестратора саги (MassTransit + таймеры + опциональный Kafka consumer)
dotnet run --project backend/services/Order/src/Hosts/ProductsFlow.Order.Host.SagaWorker

# 4. Запустить воркер ретрансляции PostgreSQL Outbox -> Apache Kafka
dotnet run --project backend/services/Order/src/Hosts/ProductsFlow.Order.Host.OutboxWorker

# 5. Строгая сборка и запуск тестов с покрытием Cobertura
dotnet build backend/ProductsFlow.sln -c Release -p:GenerateDocumentationFile=true -warnaserror
dotnet test backend/ProductsFlow.sln -c Release --no-build --collect:"XPlat Code Coverage"
```

### Основные переменные окружения

| Секция | Ключевые переменные | Где используется |
| --- | --- | --- |
| `OrderPostgres` | `ConnectionString`, `CommandTimeoutSeconds`, `MaxPoolSize`, `MinPoolSize` | Все 4 хоста |
| `OrderMigrator` | `SagaConnectionString`, `InitialScriptPath` | `Host.Migrator` |
| `OrderCatalogClient` | `BaseAddress`, `TimeoutSeconds`, `PooledConnectionLifetimeSeconds` | `Host.Api` |
| `OrderKafka` | `BootstrapServers`, `ClientId`, `ConsumerGroupId`, `EnableIdempotence`, `FlushTimeoutSeconds` | `Host.Api`, `Host.OutboxWorker`, `Host.SagaWorker` |
| `OrderOutboxWorker` | `Enabled`, `BatchSize`, `PollIntervalMilliseconds`, `MaxRetryDelaySeconds` | `Host.OutboxWorker` |
| `OrderSagaWorker` | `ConnectionString`, `RabbitMqAddress`, `RabbitMqUsername`, `RabbitMqPassword`, `EnableKafkaReplyConsumer`, `OperationTimeoutSeconds` | `Host.SagaWorker` |
| `OrderApi` / `Keycloak` | `HttpPort`, `AllowLegacyIdentityTokens`, `Keycloak__Authority`, `Keycloak__OrderAudience` | `Host.Api` |
| `Observability` / `OTEL_*` | `OTEL_EXPORTER_OTLP_ENDPOINT`, `Observability__ShutdownTimeoutSeconds`, `Observability__PrometheusEnabled` | Все 4 хоста |
| `.NET GC (Docker/K8s)` | `DOTNET_gcServer=1` (`0` в `Migrator`), `DOTNET_GCDynamicAdaptationMode=1`, `DOTNET_GCHeapHardLimitPercent=0x4B` | Все 4 хоста |
