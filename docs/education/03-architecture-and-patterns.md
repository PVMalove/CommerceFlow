# Архитектура и паттерны проектирования в ProductsFlow (Обзор и карта решений)

> Системный путеводитель по архитектурным стилям, **SOLID / GRASP**, **Clean Architecture + DDD**, выбору **Monolith vs Modular Monolith vs Microservices**, **Sync (REST/gRPC) vs Async (Events/Commands)** и распределённым паттернам проекта ProductsFlow — со ссылками на отдельные глубокие разборы каждого паттерна (`05`–`09`).

---

## 1. Архитектурные стили: Monolith vs Modular Monolith vs Microservices

На собеседовании важно уметь объяснять не только «как устроены микросервисы», но и **почему** они выбраны и какую цену система за это платит:

| Критерий | Монолит | Модульный монолит | Микросервисы (ProductsFlow) |
| --- | --- | --- | --- |
| **Границы модулей** | Слабые, общая БД | Строгие C#-сборки + Architecture Tests + разные схемы БД | Физически отдельные процессы, БД, репозитории/деплойменты |
| **Транзакции** | Один локальный ACID `BEGIN/COMMIT` | Локальный ACID или Outbox между модулями | **Нет распределённых ACID-транзакций** → Outbox, Inbox, Saga, Eventual Consistency |
| **Независимое масштабирование и изоляция отказов** | Нет | Нет (утечка памяти одного модуля валит весь процесс) | **Да:** `Catalog` (полиглотный Read/Search), `Order` (Kafka/Saga), `Support` (Whisper/Telegram), `Identity` (критичные секреты Keycloak) изолированы физически |
| **Независимость технологий (Polyglot)** | Ограничена | Ограничена | `Catalog` — MS SQL + PG + OpenSearch + Redis; `Order` — PG + Kafka; `Identity`/`Inventory`/`Payment` — PG |
| **Операционная цена** | Минимальная | Низкая | Высокая: K8s, Helm, OpenTelemetry, распределённая трассировка, контракты, совместимость версий |

> **Правило зрелого архитектора:** микросервисы оправданы там, где есть **разные профили нагрузки** (поиск в OpenSearch vs транзакционный чекаут vs транскрибация голоса), **разные границы безопасности** (`Identity.Host.Worker` с Admin-секретом Keycloak) и **независимые Bounded Contexts**. Подробная карта всех 6 сервисов — в [09-microservices-breakdown.md](09-microservices-breakdown.md).

---

## 2. Clean Architecture + DDD + Architecture Tests

Каждый микросервис (эталон — `Catalog`, тиражируется на `Order`, `Identity`, `Inventory`, `Support`) разделён на строгие слои с **однонаправленными зависимостями внутрь** (Dependency Inversion Principle):

```mermaid
flowchart TB
    Hosts["Hosts<br/>(Host.Api, Host.*Worker, Host.Migrator)<br/>Композиция DI, HTTP/gRPC, BackgroundService"]
    Infra["Infrastructure<br/>(Persistence.SqlServer/Postgres, Search, Storage, IdentityClient, Messaging)<br/>Реализации портов, EF Core, Npgsql, RabbitMQ, Kafka"]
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

### Автоматическая защита границ (Architecture Tests)
Вместо устных договорённостей используются рефлексивные тесты (`CatalogArchitectureTests.cs`, `IdentityObservabilityIntegrationTests.IdentityWorkerAssemblyHasNoAspNetCoreDependency`):
- `Domain` не зависит от EF Core, ASP.NET Core, RabbitMQ, Kafka, MediatR.
- `Contracts` не ссылается на `Domain` (внешний контракт не «протекает» внутренними агрегатами).
- Воркеры и миграторы не ссылаются на `Microsoft.AspNetCore.*` (собираются на минимальном `mcr.microsoft.com/dotnet/runtime:10.0`).

---

## 3. SOLID и GRASP на реальных классах ProductsFlow

| Принцип | Суть | Реальный пример в проекте |
| --- | --- | --- |
| **S — Single Responsibility** | Один класс / хост имеет одну причину для изменения | В `Catalog` 4 отдельных воркера (`OutboxWorker`, `OwnerWorker`, `ReadModelWorker`, `SearchWorker`) вместо одного «комбайна»; `IdentityDeactivationService` отделён от `KeycloakAccountRevoker` |
| **O — Open/Closed** | Расширяемость без переписывания ядра | 3-слойный Scrutor Decorator Pipeline (`Logging → Metrics → Validation → Handler`): новая сквозная логика добавляется новым декоратором без правки десятков хендлеров |
| **L — Liskov Substitution** | Реализация не нарушает контракт интерфейса | `UnconfiguredRevoker : IKeycloakAccountRevoker` безопасно возвращает `access_denied` (fail-closed) вместо непредсказуемого `NotImplementedException` |
| **I — Interface Segregation** | Узкие целевые интерфейсы вместо «толстых» | Разделённые `ICommandHandler<in TCommand, TResponse>` и `IQueryHandler<in TQuery, TResponse>` вместо одного `IProductService` на 30 методов |
| **D — Dependency Inversion** | Верхние слои зависят от абстракций, а не от БД/брокера | `Identity.Domain` определяет `IUserRepository`, `IIdentityUnitOfWork`, а `Identity.Infrastructure` реализует их на Npgsql |
| **GRASP: Information Expert** | Логика живёт там, где лежат данные | `User.Deactivate()` / `User.RequestReactivation()` и `PaymentAuthorization.RecordCaptureOutcome()` сами проверяют свои инварианты |
| **GRASP: Protected Variations** | Изоляция нестабильной внешней зависимости за адаптером | `IKeycloakAccountRevoker`, `SupportIdentityGateway`, `Order.CatalogClient`, `TimeProvider` |

---

## 4. Тактический DDD + Result Pattern (Railway-Oriented Programming)

| Паттерн | Назначение | Реализация в ProductsFlow |
| --- | --- | --- |
| **Aggregate Root** | Граница транзакционной согласованности (инвариантов) и единственная точка входа для мутаций | `Product` (`Catalog`), `User` (`Identity`), `Order` / `Cart` (`Order`), `PaymentAuthorization` (`Payment`), `Ticket` (`Support`) |
| **Value Object (VO)** | Неизменяемое значение без идентичности; сам гарантирует валидность (*Parse, don't validate*) | `ProductPrice` (`readonly record struct` на `decimal`), `ProductId`, `OwnerId`, `Email`, `RawPassword`, `SearchRevision` |
| **Domain Event** | Иммутабельный факт в прошлом времени (`*.v1`/`*.v2`) | `ProductCreatedEvent`, `UserEvent("user.deactivation_requested.v1")`, `OwnerWriteBarrierCommitted` |
| **Domain Service / Policy** | Бизнес-правило, не принадлежащее одной сущности | `ProductVisibilityPolicy`, `CheckoutEligibilityPolicy`, `ProductStateEvolver` |
| **Repository & Unit of Work** | Загрузка/сохранение агрегатов и единая атомарная граница транзакции (агрегат + аудит + outbox) | `IUserRepository`, `IIdentityUnitOfWork`, `ICatalogUnitOfWork` |
| **Snapshot / Reconstitution** | Восстановление агрегата из БД без генерации ложных доменных событий | `User.Snapshot()` / `User.Reconstitute(UserState)`, `ProductStateData` |

### Result Pattern (`CSharpFunctionalExtensions`: `Result<T, DomainError>`)
- **Ожидаемые бизнес-ошибки** (`already_deactivated`, `reactivation_pending`, `invalid_price`, `insufficient_stock`) → возвращаются как `Result.Failure(DomainError)` (`readonly struct`, **0 аллокаций**, явная обработка на этапе компиляции) и маппятся в HTTP `400`/`403`/`404`/`409`.
- **Неожиданные сбои инфраструктуры** (`NpgsqlException`, `DbUpdateConcurrencyException`, сетевой обрыв) → остаются исключениями, запуская rollback, retry или `503`.

---

## 5. Взаимодействие микросервисов: Sync (REST/gRPC) vs Async (Events/Commands)

| Стиль | Транспорт в ProductsFlow | Когда применять | Риски и защита |
| --- | --- | --- | --- |
| **Sync HTTP/REST** | Minimal API (`Catalog`, `Identity`, `Order`, `Support`), `Identity /me` | Внешние клиенты (SPA), чтение актуального состояния (холодный путь `/me`) | Каскадные отказы → жёсткие таймауты, `SocketsHttpHandler`, локальные кэши/проекции (`owner_read_model`) на горячем пути |
| **Sync gRPC** | `Order.CatalogClient` → `Catalog.Host.Api` | Низколатентный межсервисный запрос котировки цен на чекауте (HTTP/2 + Protobuf + строгая типизация) | Сетевой сбой на чекауте → ограниченный deadline + проброс `X-Catalog-Tenant` и `X-Request-ID` |
| **Async Events (Pub/Sub)** | RabbitMQ (`Identity → Catalog / Support`), Apache Kafka (`Order Outbox`) | Слабая связанность, построение Read-Model, поиск OpenSearch, GDPR-удаление | Eventual Consistency, дубликаты, перепутанный порядок → Outbox + Inbox + монотонные версии/ревизии |
| **Async Commands (Saga)** | MassTransit (`Order ↔ Inventory ↔ Payment`) | Многошаговая распределённая бизнес-операция с компенсациями и таймаутами | Частичные сбои → State Machine, Semantic Lock, Pivot Transaction, `CompensationVersion` |

---

## 6. Навигация по углублённым разборам паттернов (`05`–`09`)

Каждый крупный архитектурный паттерн вынесен в самостоятельный файл с полной теорией, SQL/C#-примерами и вопросами для собеседований:

| Паттерн / Область | Что разобрано глубоко | Файл |
| --- | --- | --- |
| **CQRS, Event Sourcing, Polyglot Persistence, REPR** | 3 уровня CQRS, Scrutor Decorator Pipeline без MediatR, `ProductStateEvolver`, `ExpectedVersion`, Snapshots, Upcasting, Deny-by-Default в OpenSearch, Keyset Pagination (`search_after`) | [05-pattern-cqrs-event-sourcing.md](05-pattern-cqrs-event-sourcing.md) |
| **Outbox, Inbox, Идемпотентность, Saga, Брокеры** | CAP/PACELC, Dual Write vs 2PC, Transactional vs Leased Outbox (`IdentityLeasedOutbox`), 3 уровня идемпотентности (`request_fingerprint`), RabbitMQ Retry/DLQ vs Kafka, Choreography vs Orchestration Saga, Semantic Lock, Pivot Transaction | [06-pattern-outbox-inbox-saga.md](06-pattern-outbox-inbox-saga.md) |
| **БД, Индексы, Блокировки и Согласованность** | ACID, уровни изоляции (вкл. Write Skew), MVCC PostgreSQL vs MS SQL Lock Manager + RCSI, `UPDLOCK/READPAST` vs `FOR UPDATE SKIP LOCKED`, Savepoints, B-Tree/Partial/Covering/UUIDv7, Zero-Downtime миграции, EF Core тюнинг | [07-databases-indexes-locks-consistency.md](07-databases-indexes-locks-consistency.md) |
| **Фоновые воркеры и Хостинг (.NET 10)** | Жизненный цикл `IHostedService`/`BackgroundService`, Captive Dependency, каталог всех 14 воркеров + MassTransit, Reconnect Loop, Lease+Budget, Priority Polling, Backpressure, Graceful Shutdown | [08-background-workers-and-hosting.md](08-background-workers-and-hosting.md) |
| **Разбор всех 6 микросервисов** | Полные карточки `Catalog`, `Order`, `Identity`, `Inventory`, `Payment`, `Support` + два сквозных E2E-потока (Checkout Saga и Deactivation/GDPR) | [09-microservices-breakdown.md](09-microservices-breakdown.md) |

---

## 7. Production Observability, Evolution (Strangler Fig) и Kubernetes Ops

1. **Эволюция без даунтайма (Strangler Fig / Dual-Accept Cutover):**
   - Переход со старого выпуска JWT на Keycloak реализован поэтапно (`AllowLegacyIdentityTokens` → provisioning → `historical-deactivations` → переключение клиентов → удаление legacy). Подробнее — в [02-keycloak-deep-dive.md](02-keycloak-deep-dive.md).
2. **Двухуровневая наблюдаемость:**
   - `ProductsFlow.Observability.Core` (`Microsoft.NET.Sdk`, 0 ссылок на ASP.NET Core) — для воркеров и миграторов на `dotnet/runtime:10.0`.
   - `ProductsFlow.Observability` — для API: OTLP gRPC + внутренний Prometheus `GET /metrics` (никогда не публикуется в Ingress) + фильтрация `/health/*` и `/metrics` из трасс и логов.
3. **Неблокирующие SLO-метрики (`IdentitySloMetricsSampler`):**
   - Фоновый цикл раз в 15с одним SQL обновляет `volatile IdentitySloSnapshot`; Prometheus-scrape читает ссылку без единого запроса к БД.
4. **Формула Zero-502 Graceful Shutdown:**
   - `lifecycle.preStop: sleep 5` (даёт `kube-proxy`/`iptables` убрать под из балансировки) + `HostOptions.ShutdownTimeout = 20s` (завершение активных HTTP-запросов и RabbitMQ ACK) + буфер `5s` = `terminationGracePeriodSeconds: 30`.
   - Плюс `RollingUpdate maxUnavailable: 0`, `PodDisruptionBudget`, `HPA v2` и `NetworkPolicy` (zero-ingress для воркеров).
5. **Hardened контейнеры:** `runAsNonRoot: true`, `readOnlyRootFilesystem: true`, `allowPrivilegeEscalation: false`, `capabilities.drop: [ALL]`, `seccompProfile: RuntimeDefault`, multi-stage `Dockerfile` с `USER $APP_UID`.

---

## 8. Вопросы для самопроверки и собеседования

1. Когда команде стоит выбрать **модульный монолит**, а когда реально оправданы **микросервисы** (приведите аргументы на примере `Catalog`, `Identity` и `Support`)?
2. Как принцип **Dependency Inversion (D)** и **Architecture Tests** защищают проект от деградации архитектуры спустя год разработки?
3. Почему `Contracts` не имеет права ссылаться на `Domain`, даже если DTO выглядит почти так же, как сущность?
4. В чём разница между **Sync gRPC** (`Order → Catalog`) и **Async Events** (`Identity → Catalog`), и почему нельзя заменить все синхронные вызовы асинхронными (и наоборот)?
5. Чем `Result<T, DomainError>` отличается от исключений с точки зрения архитектуры (Railway-Oriented Programming) и производительности CLR?
6. Как реализуется принцип **Open/Closed (O)** в CQRS-конвейере `Catalog` через Scrutor Decorators?
7. Объясните формулу `preStop (5s) + ShutdownTimeout (20s) + buffer (5s) = terminationGracePeriodSeconds (30s)` в Kubernetes. Что произойдёт, если убрать `preStop`?
8. Как устроен паттерн **Strangler Fig / Dual-Accept Cutover** на примере миграции авторизации на Keycloak?
