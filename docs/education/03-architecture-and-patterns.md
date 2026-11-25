# Архитектура и паттерны проектирования в ProductsFlow

> Системный разбор архитектурных решений, тактических и распределённых паттернов, используемых в `Catalog`, `Identity`, `Order`, `Payment`, `Inventory` и `Support`, с привязкой к реальным файлам и вопросами для собеседований.

---

## 1. Clean Architecture + DDD + Architecture Tests

Каждый микросервис (эталон — `Catalog`, тиражируется на `Order`, `Identity` и остальные) разделён на строгие слои с **однонаправленными зависимостями внутрь** (Dependency Inversion Principle):

```mermaid
flowchart TB
    Hosts["Hosts<br/>(Host.Api, Host.*Worker, Host.Migrator)<br/>Композиция DI, HTTP/gRPC, BackgroundService"]
    Infra["Infrastructure<br/>(Persistence.SqlServer/Postgres, Search, Storage, IdentityClient, Messaging)<br/>Реализации портов, EF Core, Npgsql, RabbitMQ"]
    App["Core / Application<br/>(Commands, Queries, Decorators, Validators, Policies)<br/>Оркестрация сценариев, CQRS, транзакции"]
    Contracts["Core / Contracts<br/>(DTO, Integration Events, Saga Contracts)<br/>0 ссылок на Domain!"]
    Domain["Core / Domain<br/>(Aggregates, Entities, ValueObjects, DomainEvents, Policies, Port Interfaces)<br/>Чистая бизнес-логика, 0 ссылок на БД/HTTP/брокер"]

    Hosts --> App
    Hosts --> Infra
    Infra --> App
    Infra --> Domain
    Infra --> Contracts
    App --> Domain
    App --> Contracts
```

### Как границы защищены автоматически
- Вместо устных договорённостей используются рефлексивные **Architecture Tests** (`CatalogArchitectureTests.cs`, `IdentityObservabilityIntegrationTests.IdentityWorkerAssemblyHasNoAspNetCoreDependency`):
  - `Domain` не зависит от EF Core, ASP.NET Core, RabbitMQ, MediatR.
  - `Contracts` не ссылается на `Domain`.
  - Воркеры и миграторы не ссылаются на `Microsoft.AspNetCore.*` (собираются на минимальном `mcr.microsoft.com/dotnet/runtime:10.0`).

---

## 2. Тактический DDD (Domain-Driven Design)

| Паттерн | Назначение | Реализация в ProductsFlow |
| --- | --- | --- |
| **Aggregate Root** | Граница согласованности (инвариантов) и единственная точка входа для мутаций | `Product` (Catalog), `User` (Identity), `Order`/`Cart` (Order), `PaymentAuthorization` (Payment), `Ticket` (Support) |
| **Value Object (VO)** | Неизменяемое значение без идентичности; само гарантирует свою валидность (Parse, don't validate) | `ProductPrice` (`readonly record struct` на `decimal`), `ProductId`, `OwnerId`, `Email`, `RawPassword`, `SearchRevision` |
| **Domain Event** | Факт, уже случившийся в домене в прошлом времени (`*.v1`/`*.v2`) | `ProductCreatedEvent`, `UserEvent("user.deactivation_requested.v1")`, `OwnerWriteBarrierCommitted` |
| **Domain Service / Policy** | Бизнес-правила, не принадлежащие одной сущности или разделяющие политики видимости/допуска | `ProductVisibilityPolicy`, `CheckoutEligibilityPolicy`, `ProductStateEvolver` |
| **Repository** | Коллекционно-подобный порт загрузки/сохранения агрегатов (интерфейс в `Domain`, реализация в `Infrastructure`) | `IUserRepository` / `PostgresUserRepository`, `IProductRepository` |
| **Unit of Work** | Атомарная граница транзакции для нескольких репозиториев, аудита и outbox | `IIdentityUnitOfWork` / `PostgresIdentityUnitOfWork`, `ICatalogUnitOfWork` |
| **Snapshot / Reconstitution** | Восстановление агрегата из хранилища без повторной генерации доменных событий | `User.Snapshot()` / `User.Reconstitute(UserState)`, `ProductStateData` |

---

## 3. Result Pattern (Railway-Oriented Programming)

Вместо выбрасывания исключений (`throw new BusinessException(...)`) для ожидаемых бизнес-ошибок в проекте используется **`CSharpFunctionalExtensions`** (`Result<T, DomainError>` и `UnitResult<DomainError>`).

**Почему это лучше исключений на горячем пути:**
1. **Производительность:** создание и раскрутка стека `Exception` стоит тысячи тактов CPU и аллокации; `Result<T, E>` — это `readonly struct` (ноль аллокаций в куче!).
2. **Явность контракта:** сигнатура `Task<Result<Guid, DomainError>> RequestAsync(...)` заставляет вызывающий код обработать ошибку на этапе компиляции.
3. **Разделение бизнес-отказов и сбоев инфраструктуры:**
   - Бизнес-ошибки (`already_deactivated`, `reactivation_pending`, `user_deleted`, `invalid_price`) → `Result.Failure(DomainError)` → маппинг `ApiErrors.StatusCode` (`400`/`403`/`404`/`409`).
   - Исключения (`NpgsqlException`, `DbUpdateConcurrencyException`, `IOException`) → настоящие сбои инфраструктуры, триггерящие rollback/retry/503.

---

## 4. CQRS без MediatR + Decorator Pipeline (Scrutor) + REPR

### CQRS (Command Query Responsibility Segregation)
- **Команды (`ICommand`, `ICommand<TResponse>`)** — изменяют состояние, работают с Write-моделью и транзакциями.
- **Запросы (`IQuery<TResponse>`)** — не изменяют состояние, читают оптимизированные Read-модели (PostgreSQL Read-Model, OpenSearch, Redis).

### 3-слойный конвейер декораторов без MediatR (`Catalog.Application/Inject.cs`)
Вместо reflection/dispatch MediatR используются чистые интерфейсы `ICommandHandler<TCommand, TResponse>` и `IQueryHandler<TQuery, TResponse>` с open-generic декораторами через **Scrutor**:

```mermaid
flowchart LR
    EP["Minimal API Endpoint<br/>(Vertical Slice REPR)"] --> LOG["1. LoggingDecorator<br/>([LoggerMessage] zero-alloc)"]
    LOG --> MET["2. MetricsDecorator<br/>(OpenTelemetry Meter)"]
    MET --> VAL["3. ValidationDecorator<br/>(Singleton FluentValidation)"]
    VAL --> HND["4. Command/Query Handler<br/>(Доменная логика + UoW)"]
```

- Порядок вызовов `services.Decorate(...)` идёт **изнутри наружу** (сначала `Validation`, затем `Metrics`, затем `Logging`), поэтому запрос проходит `Logging → Metrics → Validation → Handler`.
- Валидаторы `FluentValidation` регистрируются как **Singleton**, так как `AbstractValidator<T>` компилирует Expression Trees один раз в конструкторе.

### Vertical Slice REPR (Request-Endpoint-Response)
Вместо «толстых» контроллеров на тысячи строк каждый маршрут Minimal API выделен в свой класс `IEndpoint`, автоматически регистрируемый через Scrutor, с `static`-лямбдами и сохранением проверенного субъекта в `HttpContext.Features`.

---

## 5. Event Sourcing и Polyglot Persistence (Catalog)

В `Catalog` применён паттерн **Event Sourcing** + **CQRS с полиглотным хранилищем**:

```mermaid
flowchart LR
    API["Catalog Host.Api"] -->|"Write (ES + Outbox)"| MSSQL["MS SQL Server<br/>Event Store + Sync Projection<br/>+ Outbox"]
    API -->|"Read Cards"| PG["PostgreSQL<br/>Read-Model"]
    API -->|"Search + 1st Page"| OS["OpenSearch + Redis"]
    API -->|"Images"| S3["MinIO / S3"]

    MSSQL --> OW["OutboxWorker"]
    OW --> MQ["RabbitMQ"]
    MQ --> RMW["ReadModelWorker"] --> PG
    MQ --> SW["SearchWorker"] --> OS
    MQ --> OWN["OwnerWorker<br/>(Identity Events)"] --> MSSQL
```

- **Агрегат `Product`** хранит состояние одной структурой `ProductStateData` и вычисляет все переходы чистой функцией `ProductStateEvolver` (`(State, Event) → NewState`).
- **Optimistic Concurrency:** при сохранении в поток событий проверяется ожидаемая версия (`ExpectedVersion`) + в `User` проверяется `version` (`IsConcurrencyToken()`), что защищает от перезаписи устаревшим состоянием (`DbUpdateConcurrencyException`).
- **Разделение воркеров:** каждый фоновый процесс (`OwnerWorker`, `OutboxWorker`, `SearchWorker`, `ReadModelWorker`) масштабируется и падает независимо, не ломая API.

---

## 6. Распределённые паттерны надёжности

### 1. Transactional Outbox + Leased Outbox (без удержания соединения БД)
**Проблема Dual Write:** нельзя атомарно записать в PostgreSQL и отправить сообщение в RabbitMQ. Если процесс упадёт между ними — событие потеряется или уйдёт «фантомное» событие откаченной транзакции.

**Решение в ProductsFlow (`IdentityLeasedOutbox`, `PostgresEventOutbox`):**
1. Бизнес-изменение + запись в `outbox_messages` коммитятся в **одной локальной транзакции БД**.
2. Воркер захватывает пачку сообщений коротким SQL-запросом с **`FOR UPDATE SKIP LOCKED`**, записывая случайный `lease_id` и `next_attempt_at = now + lease`.
3. **Соединение PostgreSQL сразу возвращается в пул ДО сетевой публикации в RabbitMQ / HTTP-вызова к Keycloak!** (Критично для High-Throughput: сетевая задержка IdP или брокера никогда не исчерпает пул соединений БД!)
4. После подтверждения публикации (Publisher Confirms) воркер помечает строку `published_at = now()`, проверяя `WHERE lease_id = @lease`. Если аренда успела истечь и её перехватил другой воркер, старый результат безопасно игнорируется.

### 2. Idempotent Consumer (Inbox Pattern)
Поскольку Outbox гарантирует доставку **At-Least-Once**, потребитель обязан быть идемпотентным:
- В `Catalog` (`ApplyIdentityEventHandler`) в одной транзакции сначала выполняется `TryClaimAsync(messageId)` в таблицу inbox (`processed_identity_events` с PK `message_id`), затем обновляется `owner_read_model` с проверкой монотонности версии (`last_event_id < incoming_id`), и только потом фиксируется транзакция и отправляется ручной `ACK` в RabbitMQ.
- Повторная доставка или запоздалое старое событие с меньшим `message_id` не ломают более новое состояние.

### 3. Saga / State Machine (`OrderSagaStateMachine` в MassTransit)
Оформление заказа затрагивает несколько сервисов (`Order`, `Inventory`, `Payment`). 2PC (двухфазный коммит) между микросервисами не масштабируется и блокирует ресурсы.

```mermaid
stateDiagram-v2
    [*] --> AwaitingReservation: CheckoutSubmitted
    AwaitingReservation --> AwaitingAuthorization: InventoryReserved
    AwaitingReservation --> Failed: ReservationFailed / Timeout
    AwaitingAuthorization --> AwaitingAllocation: PaymentAuthorized
    AwaitingAuthorization --> Compensating: AuthFailed (Release Inventory)
    AwaitingAllocation --> AwaitingCapture: InventoryAllocated
    AwaitingAllocation --> Compensating: AllocationFailed (Void Auth + Release)
    AwaitingCapture --> Completed: PaymentCaptured
    AwaitingCapture --> Compensating: CaptureFailed (только после сверки!)
    Compensating --> Cancelled: Все компенсации подтверждены
```

- **Важный инвариант в `Payment`:** при неопределённом исходе списания (`PspCaptureOutcome.Unknown`) автоматическая отмена запрещена — требуется явная сверка (`ReconcileCapture`), чтобы не отменить реально списанные деньги.

### 4. Криптографическая верификация межсервисных подтверждений (`OwnerBarrierProof`)
Подтверждение `catalog.owner_write_barrier_committed.v1` подписывается общим 32-байтным HMAC-ключом (`DeactivationProofKey`), доступным только `Catalog.Host.OwnerWorker` и `Identity.Host.Worker`. Даже при доступе постороннего продюсера к очереди RabbitMQ поддельное подтверждение отклоняется.

---

## 7. Production Observability и Kubernetes Ops (эталон Catalog и Identity)

1. **Двухуровневая наблюдаемость:**
   - `ProductsFlow.Observability.Core` (чистый `Microsoft.NET.Sdk`, без ASP.NET Core) — для воркеров и миграторов на `dotnet/runtime:10.0`.
   - `ProductsFlow.Observability` (ASP.NET Core) — для API: OTLP gRPC + внутренний Prometheus `GET /metrics` (никогда не публикуется в Ingress) + фильтрация `/health/*` и `/metrics` из трасс и логов.
2. **Неблокирующие SLO-метрики (`IdentitySloMetricsSampler`):**
   - Фоновый цикл раз в 15с одним SQL обновляет `volatile IdentitySloSnapshot`; Prometheus-scrape читает ссылку без единого запроса к БД.
3. **Формула Zero-502 Graceful Shutdown:**
   - `lifecycle.preStop: sleep 5` (даёт `kube-proxy`/`iptables` убрать под из балансировки) + `HostOptions.ShutdownTimeout = 20s` (завершение активных HTTP-запросов и RabbitMQ ACK) + буфер `5s` = `terminationGracePeriodSeconds: 30`.
   - Плюс `RollingUpdate maxUnavailable: 0`, `PodDisruptionBudget`, `HPA v2` и `NetworkPolicy` (zero-ingress для воркеров).
4. **Hardened контейнеры:** `runAsNonRoot: true`, `readOnlyRootFilesystem: true`, `allowPrivilegeEscalation: false`, `capabilities.drop: [ALL]`, `seccompProfile: RuntimeDefault`, multi-stage `Dockerfile` с `USER $APP_UID`.

---

## 8. Вопросы для самопроверки и собеседования

1. В чём разница между **Transactional Outbox** и **Leased Outbox** (`FOR UPDATE SKIP LOCKED` + `lease_id`), и почему нельзя держать открытую транзакцию PostgreSQL во время публикации в RabbitMQ?
2. Почему в микросервисах доставка «ровно один раз» (Exactly-Once) достигается связкой **At-Least-Once + Idempotent Consumer (Inbox)**, а не настройками брокера?
3. В чём отличие **Orchestration Saga** (`OrderSagaStateMachine`) от **Choreography** (цепочка событий `Identity → Catalog`)? Почему в ProductsFlow применены оба подхода в разных задачах?
4. Почему в `Catalog` для CQRS выбраны прямые интерфейсы + Scrutor Decorators вместо MediatR?
5. Зачем `Product` разделяет Write DB (Event Store в MS SQL Server), Read-Model (PostgreSQL) и Search (OpenSearch)? Какие проблемы согласованности это порождает (Eventual Consistency) и как с ними работать?
6. Чем `Result<T, DomainError>` отличается от исключений с точки зрения архитектуры и производительности CLR?
7. Объясните формулу `preStop (5s) + ShutdownTimeout (20s) + buffer (5s) = terminationGracePeriodSeconds (30s)` в Kubernetes. Что произойдёт, если убрать `preStop`?
8. Зачем нужны Architecture Tests, если правила слоёв описаны в документации?
