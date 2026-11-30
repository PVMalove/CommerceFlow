# Образовательная база знаний ProductsFlow (подготовка к Middle+ / Senior .NET)

> Полный сборник теоретических и практических конспектов по безопасности, **Keycloak 26.8.2**, архитектуре микросервисов, распределённым паттернам (**CQRS, Event Sourcing, Outbox, Inbox, Saga**), базам данных (индексы, блокировки, MVCC, миграции), фоновым воркерам и внутреннему устройству **C# 12/13 / .NET 10** — с Mermaid-схемами, реальными примерами из кода `ProductsFlow` и **120+ вопросами к собеседованиям**.

---

## Карта материалов (11 тематических модулей)

| № | Файл | Тема и ключевое содержание |
| --- | --- | --- |
| 1 | [01-authn-authz-microservices.md](01-authn-authz-microservices.md) | **AuthN / AuthZ в микросервисах:** AuthN vs AuthZ, RBAC/ABAC/ReBAC, Cookies/CSRF/CORS vs Bearer JWT/BFF, OAuth 2.0/2.1 & OIDC, анатомия JWT, `JwksAccessTokenVerifier` + Double-Checked Locking, Multi-Tenancy, гонка деактивации и записи, OWASP-атаки |
| 2 | [02-keycloak-deep-dive.md](02-keycloak-deep-dive.md) | **Keycloak 26.8.2 Deep Dive:** границы ответственности, Online vs Offline сессии, разбор `productsflow-realm.json` (10 клиентов, 7 scopes), аннотированные JWT, Standard Token Exchange V2, двухфазная деактивация, согласованная реактивация + Grace Window 30s, Reconciliation (`keycloak_disabled_drift`), Zero-Downtime Cutover |
| 3 | [03-architecture-and-patterns.md](03-architecture-and-patterns.md) | **Архитектура и паттерны (Обзор):** Monolith vs Modular Monolith vs Microservices, Clean Architecture + DDD + Architecture Tests, SOLID & GRASP на коде проекта, Result Pattern, Sync (REST/gRPC) vs Async, Observability и Kubernetes Zero-502 Graceful Shutdown |
| 4 | [04-csharp-dotnet-language-theory.md](04-csharp-dotnet-language-theory.md) | **C# 12/13 и .NET 10 Deep Dive:** стек/куча/`readonly record struct`/`sealed`, Primary Constructors, Pattern Matching, DI Lifetimes + Captive Dependency + `IOptions/Snapshot/Monitor`, LINQ `IEnumerable` vs `IQueryable` & Expression Trees, Exception Filters `when`, `async`/`await` State Machine, `IAsyncEnumerable`, `Span<T>`/`Memory<T>`/`ArrayPool<T>`, `HttpClient`, `TimeProvider`, CLR GC + DATAS + `0x4B`, xUnit + Testcontainers |
| 5 | [05-pattern-cqrs-event-sourcing.md](05-pattern-cqrs-event-sourcing.md) | **Паттерны CQRS, Event Sourcing и Polyglot Persistence:** 3 уровня CQRS, Scrutor Decorator Pipeline без MediatR, агрегат `Product` + `ProductStateEvolver` + `ExpectedVersion` + Snapshots + Upcasting, MS SQL + PG Read-Model + OpenSearch + Redis + MinIO, Deny-by-Default в поиске, Keyset Pagination (`search_after`), Vertical Slice REPR |
| 6 | [06-pattern-outbox-inbox-saga.md](06-pattern-outbox-inbox-saga.md) | **Паттерны Outbox, Inbox, Идемпотентность и Saga:** CAP/PACELC, Dual Write vs 2PC, Transactional vs Leased Outbox, At-Least-Once + 3 уровня идемпотентности (`request_fingerprint`), RabbitMQ Retry/DLQ vs Apache Kafka, Choreography vs Orchestration Saga, Semantic Lock (`cart_lines`), Pivot Transaction, `OrderSagaStateMachine` (`CompensationVersion`, `Payment.Unknown`) |
| 7 | [07-databases-indexes-locks-consistency.md](07-databases-indexes-locks-consistency.md) | **БД, Индексы, Блокировки и Согласованность:** ACID, уровни изоляции и аномалии (вкл. Write Skew), MVCC PostgreSQL vs MS SQL Lock Manager + RCSI, `UPDLOCK/READPAST` vs `FOR UPDATE SKIP LOCKED`, дедлоки и Savepoints, B-Tree / Leftmost Prefix / Covering / Clustered vs UUIDv7 / Partial / Expression индексы, Zero-Downtime миграции (`CONCURRENTLY`, `NOT VALID`), оптимизация EF Core |
| 8 | [08-background-workers-and-hosting.md](08-background-workers-and-hosting.md) | **Фоновые воркеры и Хостинг (.NET 10):** `IHostedService`/`BackgroundService` lifecycle, Captive Dependency и 3 решения, полный каталог всех 14 воркеров + MassTransit, Reconnect Loop, Lease + Budget (Fencing Token), Priority Polling, Backpressure, Exponential Backoff + Jitter, Zero-Ingress worker hosts |
| 9 | [09-microservices-breakdown.md](09-microservices-breakdown.md) | **Разбор всех 6 микросервисов ProductsFlow:** карта системы, глубокие карточки **`Catalog`**, **`Order`**, **`Identity`**, **`Inventory`**, **`Payment`**, **`Support`** (БД, инварианты, хосты, интеграции) + два сквозных E2E-потока (Checkout Saga и Deactivation/GDPR) |
| 10 | [10-inventory-sharding-and-partitioning.md](10-inventory-sharding-and-partitioning.md) | **Партиционирование и шардирование Inventory:** PostgreSQL HASH-партиции, два PostgreSQL-шарда с логической репликацией, MongoDB с двумя шардами, проверка маршрутизации и практический стенд |
| 11 | [11-catalog-category-sharding.md](11-catalog-category-sharding.md) | **Шардирование Catalog по категориям:** два PostgreSQL-сервера, LIST-партиции, маршрутизация SQL и смена категории |

---

## Рекомендуемый маршрут изучения

```mermaid
flowchart LR
    A["04: C# / .NET 10<br/>База языка, async, DI, GC"] --> B["03: Архитектура<br/>Clean, DDD, SOLID"]
    B --> C["09: Карта 6 сервисов<br/>Catalog, Order, Identity,<br/>Inventory, Payment, Support"]
    C --> D["05: CQRS + Event Sourcing<br/>06: Outbox + Inbox + Saga"]
    D --> E["07: БД, Индексы, Блокировки<br/>08: Воркеры и Хостинг"]
    E --> F["01: AuthN / AuthZ<br/>02: Keycloak 26.8 Deep Dive"]
```

### Быстрые треки подготовки к собеседованию
- **Фокус «Язык .NET / C# + SQL»:** `04` → `07` → `08`
- **Фокус «System Design / Микросервисы»:** `03` → `09` → `05` → `06` → `07`
- **Фокус «Безопасность / OAuth2 / Keycloak»:** `01` → `02` → раздел Multi-Tenancy и Worker-изоляции в `08`

> **Совет по тренировке:** в конце каждого файла есть от 8 до 25 контрольных вопросов. Закрывайте конспект, проговаривайте ответ вслух за 60–90 секунд с привязкой к реальному классу из ProductsFlow, а затем сверяйтесь со схемами и кодом.
