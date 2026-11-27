# Архитектурное и Highload-ревью микросервисов ProductsFlow (состояние ДО рефакторинга)

- **Дата фиксации:** 2026-11-27
- **Область аудита:** 5 мигрированных микросервисов (**Catalog**, **Identity**, **Order**, **Inventory**, **Support**) + общие библиотеки `backend/libs/`
- **Исключено из области:** микросервис **Payment**
- **Базовый стандарт highload-проверки:** `/home/malove/Projects/Code/Python/ProductsFlow/docs/highload_architecture.md`
- **Назначение документа:** зафиксировать объективный срез (baseline) состояния кодовой базы, K8s/Helm-инфраструктуры и соответствия принципам highload **до** проведения точечного highload- и production-рефакторинга.

---

## 1. Общий вердикт

Фундамент платформы зрелый: 3-зонная архитектура, Bulkhead-изоляция хостов (22 независимых хоста), Transactional Outbox/Inbox, `FOR UPDATE SKIP LOCKED`, keyset-пагинация, CQRS с физическим разделением хранилищ (SQL Server + PostgreSQL Read-Model + OpenSearch + Redis в `Catalog`, PostgreSQL + MongoDB в `Inventory`), жесткий security-профиль контейнеров (`runAsNonRoot`, `readOnlyRootFilesystem`, закрытый `/metrics` вне Ingress) и OpenTelemetry.

Главные риски перед реальным продакшн-трафиком сосредоточены в трех областях:
1. **Незавершенный wiring и неполный Helm-деплой:** три воркера `Support` работают на `NoOp`/idle-режиме, а Helm-чарты `Inventory` и `Support` содержат только `job-migrator.yaml`.
2. **Системные пробелы по highload-устойчивости:** во всем `backend/` полностью отсутствуют Circuit Breaker, Rate Limiting, HTTP-сжатие (Gzip/Brotli), нагрузочные тесты в CI/CD и кэширование профилей Identity на горячих путях.
3. **Горячие синхронные узкие места:** N последовательных HTTP/1.1-запросов к Catalog внутри открытой транзакции БД при checkout в `Order`, шторм синхронных запросов к Identity + Keycloak на каждый кадр WebSocket в `Support`, а также N+1 SQL-запросов внутри `ClaimExpiredAsync` в `Inventory`.

| Сервис | Код и архитектура | K8s / Helm готовность | Highload-готовность | Главный блокер (до рефакторинга) |
| :--- | :---: | :---: | :---: | :--- |
| **Catalog** | 9/10 | 9/10 | 7/10 | Нет Circuit Breaker/Rate Limit, синхронный `/users/me` без кэша, нет `topologySpreadConstraints` |
| **Identity** | 8.5/10 | 9/10 | 6.5/10 | Нет Rate Limiting на auth/profile edge, нет кэша `/users/me`, `IOptionsMonitor` заморожен в Singleton |
| **Order** | 8/10 | 9/10 | 6/10 | N последовательных HTTP/1.1 quote-вызовов **внутри транзакции БД** при checkout, нет Circuit Breaker |
| **Inventory** | 8.5/10 | **4/10 (P0)** | 6.5/10 | В Helm-чарте только `job-migrator.yaml` (0 подов API/воркеров), N+1 в `ClaimExpiredAsync` |
| **Support** | **5.5/10 (P0)** | **4/10 (P0)** | 4.5/10 | 3 воркера на `NoOp`/idle, Helm без деплойментов, WebSocket-шторм в Identity+Keycloak, `replicas: 1` Telegram |

---

## 2. Детальное ревью по микросервисам

### 2.1. Catalog

**Сильные стороны:**
- Эталонный CQRS + Polyglot Stack: SQL Server Write DB, PostgreSQL Dapper Read-Model, OpenSearch + Redis.
- Единственный сервис с полноценным **Cache-Aside + Cache Stampede Prevention** (`Single-Flight` в [CachedProductSearchReader.cs](../../backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/CachedProductSearchReader.cs#L49-L61)) и строгим **fail-open** при отказе Redis ([CachedProductSearchReader.cs](../../backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/CachedProductSearchReader.cs#L74-L79)).
- Корректная двунаправленная keyset-пагинация в [SqlServerProductListQuery.cs](../../backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Persistence.SqlServer/Repositories/SqlServerProductListQuery.cs#L88-L103) (`Take(limit + 1)` внутри `BuildQuery`, без `OFFSET`).
- Полный Helm-чарт (`deployment-*`, `hpa.yaml`, `pdb.yaml`, `networkpolicy.yaml`, `job-migrator.yaml`) и разделение портов HTTP/1.1 + gRPC HTTP/2 (`8080`/`8081`).

**Замечания:**
- **[P1] Синхронный некэшируемый вызов Identity + Keycloak Token Exchange на каждом авторизованном запросе:** [HttpIdentityGateway.cs](../../backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/HttpIdentityGateway.cs#L59-L76) при каждом обращении выполняет Token Exchange в Keycloak + `GET /api/v1/users/me` в Identity без кэша и без Circuit Breaker. При росте RPS или деградации Identity/Keycloak это блокирует весь write-трафик Catalog.
- **[P1] REST-порт жестко ограничен `HttpProtocols.Http1`, нет сжатия ответов:** в [Program.cs](../../backend/services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.Api/Program.cs#L15) REST-листенер зафиксирован на `Http1`, `AddResponseCompression` отсутствует. Для JSON-витрины и карточек товаров это лишний сетевой трафик и latency.
- **[P2] Нет `topologySpreadConstraints` в K8s/Helm:** в `backend/services/Catalog/k8s/` и `backend/services/Catalog/helm/catalog/templates/` нет распределения подов по зонам доступности (Multi-AZ).

---

### 2.2. Identity

**Сильные стороны:**
- Две изолированные OIDC-схемы (`identity-api` и `identity-profile` с белым списком `azp`) в [Inject.cs](../../backend/services/Identity/src/Hosts/ProductsFlow.Identity.Host.Api/Inject.cs#L105-L117).
- Явная настройка пула PostgreSQL (`MaxPoolSize = 100`, `MinPoolSize = 5`) в [IdentityPostgresOptions.cs](../../backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Persistence.Postgres/IdentityPostgresOptions.cs#L24-L38).
- Полный Helm-чарт (HPA, PDB, NetworkPolicy, Migrator PreSync Job).

**Замечания:**
- **[P1] Hot-reload секретов Keycloak сломан в Singleton-фабрике:** в [Inject.cs](../../backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Keycloak/Inject.cs#L65-L78) регистрируется Singleton `IKeycloakAccountRevoker`, который однократно читает `IOptionsMonitor<KeycloakRevocationOptions>.CurrentValue` и фиксирует `HttpClient` и `options` навсегда. Ротация `RevocationClientSecret` в K8s Secret без рестарта подов не применится.
- **[P1] Отсутствует Rate Limiting и кэширование профиля `/api/v1/users/me`:** Identity выступает центральной синхронной зависимостью для `Catalog` и `Support`. Без краткоживущего кэша (например, Redis TTL 15-30s с явной инвалидацией при смене роли/блокировке) и Rate Limiter всплеск трафика в любом downstream-сервисе напрямую кладет БД Identity.
- **[P2] Нет настройки Kestrel в [Program.cs](../../backend/services/Identity/src/Hosts/ProductsFlow.Identity.Host.Api/Program.cs#L1-L7):** не отключен заголовок `Server` (`AddServerHeader = false`), не задан `MaxRequestBodySize`, не настроено сжатие ответов.

---

### 2.3. Order

**Сильные стороны:**
- Грамотная оркестрация саг с конкурентно-безопасным `ForUpdate(LockBehavior.SkipLocked)` + `Take(batchSize)` в [OrderSagaTimeoutDispatcher.cs](../../backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Timeouts/OrderSagaTimeoutDispatcher.cs#L33-L36) и [PostgresSagaOutboxPublisher.cs](../../backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Outbox/PostgresSagaOutboxPublisher.cs#L40).
- Корректный ручной commit Kafka offset строго после обработки/DLQ и `consumer.Close()` в `finally` ([OrderKafkaSagaReplyWorker.cs](../../backend/services/Order/src/Hosts/ProductsFlow.Order.Host.SagaWorker/OrderKafkaSagaReplyWorker.cs#L60-L91)).
- Идемпотентность checkout по `IdempotencyKey` + `RequestFingerprint` ([CheckoutCommandHandler.cs](../../backend/services/Order/src/Core/ProductsFlow.Order.Application/Checkout/CheckoutCommandHandler.cs#L60-L74)).
- Полный Helm-чарт (HPA, PDB, NetworkPolicy, включенный `OrderSagaWorker__EnableKafkaReplyConsumer`).

**Замечания:**
- **[P0 / Highload Bottleneck] N последовательных HTTP/1.1-запросов к Catalog внутри открытой PostgreSQL-транзакции при checkout:** в [CheckoutCommandHandler.cs](../../backend/services/Order/src/Core/ProductsFlow.Order.Application/Checkout/CheckoutCommandHandler.cs#L82-L110) цикл `foreach (var line in cart.Lines)` вызывает `await catalog.GetUnitPriceKopecksAsync(...)` по очереди для каждой позиции корзины, **удерживая открытой транзакцию БД**. При корзине из 10-20 товаров и задержке Catalog в 1-2 секунды одно оформление держит соединение из пула `OrderPostgres` 20-40 секунд, что быстро исчерпает `MaxPoolSize` под нагрузкой.
  - *Целевое исправление:* вынести получение котировок за пределы write-транзакции БД и перевести `Order.CatalogClient` на существующий gRPC HTTP/2 (`CatalogQuoteService`) с батч-методом `GetQuotesBatch(productIds)` + Circuit Breaker.
- **[P1] `HttpCheckoutQuoteProvider` без Circuit Breaker и без retry на временные сбои:** в [HttpCheckoutQuoteProvider.cs](../../backend/services/Order/src/Infrastructure/ProductsFlow.Order.CatalogClient/HttpCheckoutQuoteProvider.cs#L27-L74) явно зафиксировано отсутствие ретраев, а в [Inject.cs](../../backend/services/Order/src/Infrastructure/ProductsFlow.Order.CatalogClient/Inject.cs#L51-L72) нет resilience-политики. Также в строке 35 используется аллоцирующий LINQ `bearerToken.Any(...)` вместо `ReadOnlySpan<char>`.
- **[P2] REST-листенер зафиксирован на `HttpProtocols.Http1` без сжатия** ([Program.cs](../../backend/services/Order/src/Hosts/ProductsFlow.Order.Host.Api/Program.cs#L11)), нет `topologySpreadConstraints` в K8s/Helm.

---

### 2.4. Inventory

**Сильные стороны:**
- Чистый CQRS с PostgreSQL Write DB + MongoDB Read-Model, атомарный watermark-upsert (`projection_version < incoming`) с идемпотентной обработкой `DuplicateKey 11000` в [MongoInventoryReadModelStore.cs](../../backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.ReadModel.MongoDb/MongoInventoryReadModelStore.cs#L114-L160).
- Все 3 воркера (`SagaWorker`, `OutboxWorker`, `ReadModelWorker`) реально подключены и проверяют миграции на старте.
- `ClaimExpiredAsync` использует `Take(limit).ForUpdate(LockBehavior.SkipLocked)` ([PostgresReservationRepository.cs](../../backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Infrastructure/Repositories/PostgresReservationRepository.cs#L86-L93)).

**Замечания:**
- **[P0 / Ops Blocker] Неполный Helm-чарт `Inventory`:** каталог `backend/services/Inventory/helm/inventory/templates/` содержит **только** `_helpers.tpl` и `job-migrator.yaml`. Шаблонов для `deployment-api`, `deployment-outbox-worker`, `deployment-readmodel-worker`, `deployment-saga-worker`, `service`, `ingress`, `hpa`, `pdb`, `networkpolicy` в Helm-чарте нет (они лежат только как статические манифесты в `backend/services/Inventory/k8s/`). Деплой через ArgoCD / Helm поднимет только Job мигратора и ноль рабочих подов.
- **[P1 / Performance] N+1 SQL-запросов внутри `FOR UPDATE` транзакции в `ClaimExpiredAsync`:** в [PostgresReservationRepository.cs](../../backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Infrastructure/Repositories/PostgresReservationRepository.cs#L95-L101) после выборки пакета просроченных резервов цикл `foreach (var row in rows)` вызывает `await RestoreAsync(row, ct)`, который на каждую строку делает отдельный `SELECT` в `ReservationLines` ([строки 170-174](../../backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Infrastructure/Repositories/PostgresReservationRepository.cs#L170-L174)). Для пакета из 100 истекших резервов это 101 SQL-раундтрип под блокировкой строк.
  - *Целевое исправление:* загрузить все `ReservationLines` одним запросом `Where(line => orderIds.Contains(line.ReservationId))` и сгруппировать в памяти.
- **[P2] Неявная конфигурация пула и таймаутов MongoDB-клиента:** в [MongoInventoryReadModelStore.cs](../../backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.ReadModel.MongoDb/MongoInventoryReadModelStore.cs#L200-L206) задан только `ServerSelectionTimeout`; не настроены `MaxConnectionPoolSize`, `MinConnectionPoolSize`, `ConnectTimeout` и `SocketTimeout`.
- **[P2] Нет настройки Kestrel в [Program.cs](../../backend/services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.Api/Program.cs#L1-L9)** (`AddServerHeader = false`, `MaxRequestBodySize`, сжатие) и нет `topologySpreadConstraints`.

---

### 2.5. Support

**Сильные стороны:**
- Хорошее покрытие индексами PostgreSQL, включая `GIN`-индекс на JSONB-колонку `State` и составные индексы для keyset-пагинации в [SupportTicketRowConfiguration.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Infrastructure/Persistence/Configurations/SupportTicketRowConfiguration.cs#L12-L17).
- MassTransit EF Core Outbox (`UseBusOutbox`) корректно подключен в [SupportInfrastructure.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Infrastructure/SupportInfrastructure.cs#L110-L116).
- Единственный сервис, у которого в `k8s/deployment-api.yaml` уже задан `topologySpreadConstraints` ([deployment-api.yaml](../../backend/services/Support/k8s/deployment-api.yaml#L24)).

**Замечания:**
- **[P0 / Functional Blocker] Три воркер-хоста работают на `NoOp`/idle-заглушках:**
  - [ProductsFlow.Support.Host.TicketWorker/Inject.cs](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.TicketWorker/Inject.cs#L173-L185): `outboxTransactions` и `transport` не зарегистрированы в DI, поэтому `SupportTicketOutboxRelayService` сразу завершается в idle-режиме; MassTransit-консьюмеры (`CreateSupportTicketConsumer`, `SupportBoardChangedConsumer`, `DeleteSupportAudioConsumer`) и `SupportIdentityDeletionWorker` не подключены.
  - [ProductsFlow.Support.Host.VoiceWorker/Inject.cs](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.VoiceWorker/Inject.cs#L73-L80) и [строка 270](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.VoiceWorker/Inject.cs#L270): зарегистрирован `NoOpSupportVoiceJobProcessor` вместо реального `TranscribeSupportVoice`.
  - [ProductsFlow.Support.Host.TelegramWorker/Inject.cs](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.TelegramWorker/Inject.cs#L66-L76) и [строки 307-308](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.TelegramWorker/Inject.cs#L307-L308): зарегистрированы `NoOpSupportTelegramUpdateHandler` и `NoOpSupportTelegramNotificationDispatcher`.
  - Реальная бизнес-логика воркеров пока осталась внутри переходного `SupportInfrastructure.AddSupportRuntime(..., runWorkers: true)` ([SupportInfrastructure.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Infrastructure/SupportInfrastructure.cs#L100-L198)) и не перенесена в 3 новых Bulkhead-хоста.
- **[P0 / Ops Blocker] Неполный Helm-чарт `Support`:** в `backend/services/Support/helm/support/templates/` лежат только `_helpers.tpl` и `job-migrator.yaml`. ArgoCD при синхронизации `helm/support` не развернет ни `support-api`, ни воркеры, ни `Service`/`Ingress`/`HPA`/`PDB`/`NetworkPolicy`.
- **[P0 / Highload Amplification Bomb] WebSocket-шторм синхронных вызовов в Identity и Keycloak:** в [SupportRealtime.cs](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.Api/Http/SupportRealtime.cs#L62-L88) на **каждом** heartbeat (раз в 25с) и на **каждом** событии `board.changed` для каждого подключенного оператора вызывается `identity.ResolveAsync(token)` -> Keycloak Token Exchange + `GET /api/v1/users/me` ([SupportIdentityGateway.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Infrastructure/Identity/SupportIdentityGateway.cs#L41-L59)) без кэша. При 500 открытых вкладках операторов и 10 обновлениях доски в секунду это генерирует 5 000 RPS синхронных Token Exchange в Keycloak + 5 000 RPS в Identity.
- **[P1] Неограниченная выборка в `SERIALIZABLE`-транзакции при удалении пользователя:** [ApplySupportUserDeletion.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Infrastructure/Privacy/ApplySupportUserDeletion.cs#L33-L44) открывает `IsolationLevel.Serializable` и делает неограниченный `.ToListAsync()` всех тикетов (в том числе через `JsonContains` по `State`). Для активного оператора, участвовавшего в тысячах тикетов, это грозит OOM, таймаутом и `40001 serialization_failure` для конкурентных обращений. Нужна пакетная обработка (batching по курсору `Id` с `Take(100)`).
- **[P1] SPOF в Telegram-воркере (`replicas: 1` + `Recreate`):** [deployment-telegram-worker.yaml](../../backend/services/Support/k8s/deployment-telegram-worker.yaml#L10-L12) вынужденно держит 1 реплику из-за long-polling `getUpdates` (409 Conflict). Это нарушает принцип избыточности (Redundancy) и создает простой при каждом деплое. Highload-решение: переход на Telegram Webhook (`Host.Api` + постановка обновления в очередь RabbitMQ/Redis).
- **[P2] Мелочи `Support.Host.Api`:** в [Program.cs](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.Api/Program.cs#L21-L22) не отключен `AddServerHeader = false`; `SupportInfrastructure.cs:42` использует стандартный `AddDbContext` без явной конфигурации `MaxPoolSize`/`MinPoolSize`/`CommandTimeout` (в отличие от `Order`/`Identity`/`Inventory`).

---

### 2.6. Общие библиотеки (`backend/libs/`)

**Сильные стороны:**
- [JwksAccessTokenVerifier.cs](../../backend/libs/ProductsFlow.Security.Identity/Tokens/JwksAccessTokenVerifier.cs#L181-L234): качественный кэш JWKS с защитой от stampede (`SemaphoreSlim` + double-checked locking), `FailureBackoff` и `UnknownKeyRefreshInterval`.
- [KafkaConfigFactory.cs](../../backend/libs/ProductsFlow.Messaging.Kafka/Configuration/KafkaConfigFactory.cs#L7-L54): закреплены продакшн-гарантии `Acks.All`, `Lz4`, `CooperativeSticky`, `ReadCommitted`, `EnableAutoCommit = false` и единый DLQ-паттерн `.dlq.v1`.
- [ProductsFlow.Observability/Inject.cs](../../backend/libs/ProductsFlow.Observability/Inject.cs#L49-L84): корректная фильтрация шума `/health/*` и `/metrics` из трейсов и единая OTel-сборка для всех 22 хостов.

**Замечания:**
- **[P1] Нет единого JSON-форматтера логов в stdout:** в [ProductsFlow.Observability.Core/Inject.cs](../../backend/libs/ProductsFlow.Observability.Core/Inject.cs#L126-L142) OpenTelemetry-логирование подключается только если задан `OTEL_EXPORTER_OTLP_ENDPOINT`. Консольный вывод (`AddJsonConsole` / Serilog JSON) не настроен ни в `Observability.Core`, ни в одном из 5 сервисов (0 совпадений по всему `backend/`). В Kubernetes stdout-логи без OTLP уйдут в Loki/ELK в неструктурированном текстовом формате.
- **[P1] Нет общей библиотеки HTTP-resilience (`Microsoft.Extensions.Http.Resilience` / Polly):** все межсервисные HTTP-клиенты (`Catalog.IdentityClient`, `Catalog.Search`, `Order.CatalogClient`, `Identity.Keycloak`, `Support.Storage.Audio`, `Support.Telegram`, `Support.IdentityClient`) настраивают таймауты и `SocketsHttpHandler`, но ни один из них не имеет Circuit Breaker, Retry with Exponential Backoff + Jitter и Hedging.

---

## 3. Проверка соответствия `highload_architecture.md`

Сопоставление архитектуры 5 сервисов со всеми ключевыми принципами и чек-листами из `/home/malove/Projects/Code/Python/ProductsFlow/docs/highload_architecture.md`:

| Требование `highload_architecture.md` | Статус | Фактическое состояние (до рефакторинга) |
| :--- | :---: | :--- |
| **§4.1 / §9 Таймауты на всех внешних вызовах** | Выполнено | Таймауты заданы на всех `AddHttpClient` (`3s`-`150s`), `CommandTimeout` в SQL Server/Postgres, `ServerSelectionTimeout` в MongoDB, `MessageTimeoutSeconds` в Kafka. |
| **§4.1 / §9 Retry с Exponential Backoff** | Частично | Реализовано для брокеров/Outbox (RabbitMQ retry-stages, MassTransit intervals, `SupportTicketOutboxRelayService.ComputeBackoff`, Kafka DLQ). Для **HTTP-клиентов** (Catalog, Order, Identity, Support) автоматических ретраев с backoff + jitter нет (0 совпадений Polly/Resilience). |
| **§4.1 / §9 Circuit Breaker** | Отсутствует | **0 реализаций** по всему `backend/`. При деградации Identity, Keycloak, Catalog, OpenSearch или Whisper сервисы продолжают слать запросы до таймаута, провоцируя каскадный отказ. |
| **§9 Bulkhead (Изоляция ресурсов)** | Выполнено | 22 изолированных хоста (API, Migrator, Outbox/ReadModel/Search/Saga/Voice/Telegram воркеры) с отдельными пулами соединений, CPU/RAM лимитами и HPA. |
| **§4.1 / §9 Graceful Degradation (Fallback)** | Частично | Реализован fail-open при отказе Redis в `Catalog.Search` ([CachedProductSearchReader.cs](../../backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/CachedProductSearchReader.cs#L74-L79)) и резервный DB-скан в `Support.VoiceWorker`. Нет fallback при недоступности Identity/Keycloak и защиты от деградации Catalog в Order. |
| **§9 Redundancy и Multi-AZ** | Частично | HPA (`minReplicas: 2`) и PDB (`minAvailable: 1`) есть в `Catalog`, `Identity`, `Order` и в raw `k8s/` для `Inventory`/`Support`. Но `topologySpreadConstraints` есть **только** в `Support/k8s/deployment-api.yaml`, `Support.TelegramWorker` ограничен `replicas: 1` + `Recreate`, а Helm-чарты `Inventory` и `Support` не содержат деплойментов/PDB/HPA. |
| **§4.2 Stateless сервисы** | Выполнено | Все `Host.Api` не хранят состояние в памяти (файлы в MinIO/S3, реалтайм-сигналы Support в Redis Pub/Sub, кэш поиска в Redis, сессии через JWT/cookies без in-memory session state). |
| **§4.3 / §11.3 Async by Default** | Частично | Сильная событийная шина (Kafka + RabbitMQ + Transactional Outbox/Inbox). Но на горячих путях остались тяжелые синхронные цепочки: `Order -> Catalog` (N последовательных HTTP-запросов внутри транзакции БД), `Catalog -> Identity + Keycloak` и `Support (HTTP + WebSocket) -> Identity + Keycloak`. |
| **§4.4 / §8 Кэширование и Cache Stampede Prevention** | Только в `Catalog.Search` | `Catalog.Search` имеет Redis TTL 60s + Single-Flight (`SearchSingleFlightCoordinator`), а `JwksAccessTokenVerifier` кэширует JWKS с `SemaphoreSlim`. В `Identity`, `Order`, `Inventory` и `Support` прикладного кэширования нет. HTTP-заголовки `Cache-Control` / `ETag` и CDN-интеграция не настроены. |
| **§8 Чек-лист: Индексы БД** | Выполнено | Ключевые B-Tree и `GIN` (JSONB в Support) индексы, а также индексы MongoDB (`EnsureIndexesAsync`) определены явно. |
| **§8 Чек-лист: Connection Pooling** | Частично | Явно настроен в `Identity`, `Order`, `Inventory` (PostgreSQL `MaxPoolSize`/`MinPoolSize`) и `Catalog` (`AddPooledDbContextFactory`). Не задан явно в `SupportInfrastructure.cs` (Postgres) и `MongoInventoryReadModelStore` (`MaxConnectionPoolSize`). |
| **§8 Чек-лист: Gzip/Brotli сжатие ответов API** | Отсутствует | **0 совпадений** `AddResponseCompression` / `UseResponseCompression` во всех 5 `Host.Api`. |
| **§8 Чек-лист: HTTP/2 мультиплексирование** | Частично | Включено только для gRPC-порта `:8081` в `Catalog.Host.Api`. REST-эндпоинты в `Catalog` и `Order` принудительно ограничены `HttpProtocols.Http1`, а `Order.CatalogClient` ходит в Catalog по HTTP/1.1 вместо gRPC HTTP/2. |
| **§8 Чек-лист: Пагинация вместо выгрузки всего** | Почти выполнено | Везде используется keyset-пагинация (`Take(limit + 1)`), без `OFFSET`. Исключение: неограниченный `.ToListAsync()` в [ApplySupportUserDeletion.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Infrastructure/Privacy/ApplySupportUserDeletion.cs#L44). |
| **§4.5 / §5 CQRS (разделение чтения и записи)** | Выполнено | Полный CQRS с физически разделенными Read-Model хранилищами в `Catalog` (SQL Server -> PostgreSQL Dapper + OpenSearch) и `Inventory` (PostgreSQL -> MongoDB). В `Order`, `Identity`, `Support` логическое разделение Command/Query хендлеров и read-only `AsNoTracking()`. |
| **§4.6 Готовность к шардингу** | Частично | Все первичные ключи используют `Guid`, сервисы разделены по собственным БД, `Inventory` использует MongoDB, Kafka партиционируется по ключам агрегатов. Но для `Order`/`Catalog` не зафиксирован явный shard key (`customer_id`/`tenant_id`) в схеме БД и нет поддержки read-replicas в `Order`/`Identity`/`Support`. |
| **§10 Observability (Metrics, Logs, Traces, RED/USE, SLO)** | Частично | OTel Traces + Metrics (Runtime, ASP.NET Core, HttpClient, бизнес-`Meter` в каждом сервисе) + `/metrics` для Prometheus настроены. Пробелы: нет JSON-форматтера stdout-логов без OTLP, нет описанных SLI/SLO алертов и дашбордов (PrometheusRule / Grafana JSON) в репозитории. |
| **§11.6 Нагрузочное тестирование в CI/CD** | Отсутствует | **0 скриптов** (`k6`, `NBomber`, `Locust`) в репозитории и ни одного шага load-testing ни в одном из 5 `Jenkinsfile`. |
| **Защита периметра (Rate Limiting)** | Отсутствует | В ASP.NET Core нет `AddRateLimiter`/`UseRateLimiter` (критично для `Identity`, `Catalog` поиска, `Order` checkout и `Support` WebSocket/upload). |

---

## 4. Чек-лист плана исправлений (P0 -> P1 -> P2)

### P0 (Блокеры продакшена)
- [ ] **P0.1:** Довести Helm-чарты `Inventory` и `Support` до паритета с `Catalog`/`Identity`/`Order`: перенести деплойменты, `Service`, `Ingress`, `HPA`, `PDB`, `NetworkPolicy` из `k8s/` в `helm/{inventory,support}/templates/` с `values.yaml`.
- [ ] **P0.2:** Подключить реальные обработчики в 3 воркер-хоста `Support`: убрать `NoOpSupportVoiceJobProcessor`, `NoOpSupportTelegramUpdateHandler`, `NoOpSupportTelegramNotificationDispatcher` и idle-режим `SupportTicketOutboxRelayService`, перенеся wiring из `SupportInfrastructure.AddSupportRuntime(..., runWorkers: true)` в `Host.TicketWorker`, `Host.VoiceWorker`, `Host.TelegramWorker`.
- [ ] **P0.3:** Устранить HTTP-цикл внутри транзакции БД при checkout в `Order` ([CheckoutCommandHandler.cs](../../backend/services/Order/src/Core/ProductsFlow.Order.Application/Checkout/CheckoutCommandHandler.cs#L82-L110)): вынести получение котировок за пределы DB-транзакции и перевести `Order.CatalogClient` на батчевый gRPC HTTP/2 вызов `CatalogQuoteService`.
- [ ] **P0.4:** Убрать WebSocket-шторм в Identity+Keycloak из [SupportRealtime.cs](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.Api/Http/SupportRealtime.cs#L62-L88): проверять JWT локально через `JwksAccessTokenVerifier` на каждый кадр, а статус/роль проверять через короткий Redis-кэш (или по событиям отзыва из Identity/Kafka).

### P1 (Обязательно для highload)
- [ ] **P1.1:** Внедрить `Microsoft.Extensions.Http.Resilience` (Circuit Breaker + Exponential Backoff + Jitter + Timeout) в общую платформенную библиотеку и подключить на все межсервисные HTTP-клиенты (`Catalog.IdentityClient`, `Catalog.Search`, `Order.CatalogClient`, `Identity.Keycloak`, `Support.*`).
- [ ] **P1.2:** Добавить Rate Limiting (`AddRateLimiter`) и Response Compression (`Brotli` + `Gzip`) во все 5 `Host.Api` (плюс `AddServerHeader = false` и явный `MaxRequestBodySize` в `Identity`, `Inventory`, `Support`).
- [ ] **P1.3:** Ввести распределенный кэш (Redis + Single-Flight) для `Identity /api/v1/users/me` и горячих чтений `Inventory`/`Catalog` с явной инвалидацией при блокировке/удалении пользователя.
- [ ] **P1.4:** Исправить N+1 в `Inventory` ([PostgresReservationRepository.cs](../../backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Infrastructure/Repositories/PostgresReservationRepository.cs#L97-L101)) и батчинг в `Support` ([ApplySupportUserDeletion.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Infrastructure/Privacy/ApplySupportUserDeletion.cs#L42-L44)).
- [ ] **P1.5:** Починить hot-reload `KeycloakRevocationOptions` в [Identity.Keycloak/Inject.cs](../../backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Keycloak/Inject.cs#L65-L78) (передавать `IOptionsMonitor` внутрь `KeycloakAccountRevoker`).
- [ ] **P1.6:** Включить Structured JSON Console Logging в [ProductsFlow.Observability.Core/Inject.cs](../../backend/libs/ProductsFlow.Observability.Core/Inject.cs) по умолчанию для всех 22 хостов.

### P2 (Эволюция к 99.95%+ и Multi-AZ)
- [ ] **P2.1:** Добавить `topologySpreadConstraints` во все Helm-чарты (`Catalog`, `Identity`, `Order`, `Inventory`, `Support`).
- [ ] **P2.2:** Перевести `Support.Host.TelegramWorker` с long-polling (`replicas: 1`, `Recreate`) на Telegram Webhook с горизонтальным масштабированием.
- [ ] **P2.3:** Явно задать параметры пула соединений в `SupportDbContext` и `MongoInventoryReadModelStore` (`MaxConnectionPoolSize`, `ConnectTimeout`, `SocketTimeout`).
- [ ] **P2.4:** Добавить набор нагрузочных тестов (`k6` или `NBomber`) для критических сценариев (`Catalog` search/list, `Order` checkout, `Inventory` reserve/read, `Identity` `/users/me`) и интегрировать smoke-load стадию + SLO-пороги (`P99 < 100ms`, `error rate < 0.5%`) в `Jenkinsfile`.
