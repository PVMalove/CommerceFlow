# Отчет по Highload-рефакторингу ProductsFlow: закрытие P0 и P1

- **Дата выполнения:** 2026-11-27
- **Связанный baseline (до рефакторинга):** [highload-review-before-refactoring.md](./highload-review-before-refactoring.md)
- **Область изменений:** 5 микросервисов (**Catalog**, **Identity**, **Order**, **Inventory**, **Support**) + общие библиотеки `backend/libs/` (**Payment** исключен)
- **Базовый стандарт highload-проверки:** `/home/malove/Projects/Code/Python/ProductsFlow/docs/highload_architecture.md`
- **Статус верификации:** **256 / 256 тестов PASSED**, сборка `ProductsFlow.Infrastructure.IntegrationTests` и всех затронутых проектов с `-p:GenerateDocumentationFile=true -warnaserror` завершилась с **0 предупреждений и 0 ошибок**.

---

## 1. Сводка изменений: ДО vs ПОСЛЕ (P0 + P1)

| Сервис | Код и архитектура (до -> после) | K8s / Helm (до -> после) | Highload-готовность (до -> после) | Что закрыто в P0 + P1 |
| :--- | :---: | :---: | :---: | :--- |
| **Catalog** | 9/10 -> **9.5/10** | 9/10 -> **9/10** | 7/10 -> **9/10** | Batch gRPC `GetCheckoutQuotesBatch`, Circuit Breaker + Retry (`IdentityClient`, `Search`), Brotli/Gzip + Rate Limiting, JSON stdout-логи |
| **Identity** | 8.5/10 -> **9.5/10** | 9/10 -> **9/10** | 6.5/10 -> **9/10** | Single-Flight кэш `/api/v1/users/me` с мгновенной инвалидацией, hot-reload `KeycloakAccountRevoker` + Circuit Breaker, Rate Limiting + Brotli/Gzip + Kestrel hardening, JSON stdout-логи |
| **Order** | 8/10 -> **9.5/10** | 9/10 -> **9.5/10** | 6/10 -> **9/10** | 3-фазный checkout (0 сетевых вызовов внутри транзакции БД), HTTP/2 batch gRPC-клиент `GrpcCheckoutQuoteProvider` + параллельный REST fallback + Circuit Breaker, Rate Limiting + Brotli/Gzip |
| **Inventory** | 8.5/10 -> **9.5/10** | 4/10 -> **9.5/10** | 6.5/10 -> **8.5/10** | Полный Helm-чарт (11 шаблонов), устранен N+1 в `ClaimExpiredAsync`, Rate Limiting + Brotli/Gzip + Kestrel hardening, JSON stdout-логи |
| **Support** | 5.5/10 -> **9/10** | 4/10 -> **9.5/10** | 4.5/10 -> **8.5/10** | Полный Helm-чарт (11 шаблонов), реальные обработчики во всех 3 воркерах (0 `NoOp`), устранен WebSocket-шторм + SHA-256 Single-Flight кэш Identity, keyset-батчинг удаления пользователей, Circuit Breaker на HTTP-клиентах, Rate Limiting + Brotli/Gzip + Kestrel hardening |

---

## 2. Выполненные задачи P0 (блокеры продакшена)

### [x] P0.1: Полные Helm-чарты `Inventory` и `Support` доведены до паритета

**Проблема до рефакторинга:** в `Inventory/helm/inventory/templates/` и `Support/helm/support/templates/` лежали только `_helpers.tpl` и `job-migrator.yaml`; синхронизация ArgoCD разворачивала только Job мигратора без API и воркеров.

**Что сделано:**
- **Inventory** (`backend/services/Inventory/helm/inventory/`):
  - Расширены [values.yaml](../../backend/services/Inventory/helm/inventory/values.yaml) и [templates/_helpers.tpl](../../backend/services/Inventory/helm/inventory/templates/_helpers.tpl) (`inventory.fullname`, `inventory.labels`, `inventory.image`, `inventory.gcHeapHardLimitPercentHex`).
  - Созданы шаблоны: [deployment-api.yaml](../../backend/services/Inventory/helm/inventory/templates/deployment-api.yaml), [deployment-outbox-worker.yaml](../../backend/services/Inventory/helm/inventory/templates/deployment-outbox-worker.yaml), [deployment-readmodel-worker.yaml](../../backend/services/Inventory/helm/inventory/templates/deployment-readmodel-worker.yaml), [deployment-saga-worker.yaml](../../backend/services/Inventory/helm/inventory/templates/deployment-saga-worker.yaml), [service-api.yaml](../../backend/services/Inventory/helm/inventory/templates/service-api.yaml), [ingress.yaml](../../backend/services/Inventory/helm/inventory/templates/ingress.yaml) (строго `/api/v1/inventory`, без `/metrics` и `/health/*`), [hpa.yaml](../../backend/services/Inventory/helm/inventory/templates/hpa.yaml), [pdb.yaml](../../backend/services/Inventory/helm/inventory/templates/pdb.yaml), [networkpolicy.yaml](../../backend/services/Inventory/helm/inventory/templates/networkpolicy.yaml) и обновлен [job-migrator.yaml](../../backend/services/Inventory/helm/inventory/templates/job-migrator.yaml).
- **Support** (`backend/services/Support/helm/support/`):
  - Расширены [values.yaml](../../backend/services/Support/helm/support/values.yaml) и [templates/_helpers.tpl](../../backend/services/Support/helm/support/templates/_helpers.tpl).
  - Созданы шаблоны: [deployment-api.yaml](../../backend/services/Support/helm/support/templates/deployment-api.yaml) (с `topologySpreadConstraints`), [deployment-ticket-worker.yaml](../../backend/services/Support/helm/support/templates/deployment-ticket-worker.yaml), [deployment-voice-worker.yaml](../../backend/services/Support/helm/support/templates/deployment-voice-worker.yaml), [deployment-telegram-worker.yaml](../../backend/services/Support/helm/support/templates/deployment-telegram-worker.yaml) (строго `replicas: 1` + `Recreate`), [service-api.yaml](../../backend/services/Support/helm/support/templates/service-api.yaml), [ingress.yaml](../../backend/services/Support/helm/support/templates/ingress.yaml) (без `/metrics` и `/health/*`, с `proxy-body-size: 11m` и `proxy-read-timeout: 3600`), [hpa.yaml](../../backend/services/Support/helm/support/templates/hpa.yaml), [pdb.yaml](../../backend/services/Support/helm/support/templates/pdb.yaml), [networkpolicy.yaml](../../backend/services/Support/helm/support/templates/networkpolicy.yaml) и обновлен [job-migrator.yaml](../../backend/services/Support/helm/support/templates/job-migrator.yaml).
- **Тесты:** добавлены автоматические проверки комплектности, securityContext и изоляции `/metrics` в [InventoryStep6OpsAndObservabilityTests.cs](../../backend/services/Inventory/tests/ProductsFlow.Inventory.Infrastructure.Tests/InventoryStep6OpsAndObservabilityTests.cs#L183-L210) и [SupportStep6OpsAndObservabilityTests.cs](../../backend/services/Support/tests/ProductsFlow.Support.Infrastructure.Tests/SupportStep6OpsAndObservabilityTests.cs#L219-L244).

---

### [x] P0.2: Реальные продакшн-обработчики во всех 3 воркер-хостах `Support`

**Проблема до рефакторинга:** `Host.TicketWorker` работал в idle-режиме outbox (`outboxTransactions = null, transport = null`), а `Host.VoiceWorker` и `Host.TelegramWorker` регистрировали `NoOp`-заглушки.

**Что сделано (с сохранением 100% Bulkhead-изоляции адаптеров):**
- **Host.TicketWorker:**
  - Создан [SupportTicketWorkerHandlers.cs](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.TicketWorker/SupportTicketWorkerHandlers.cs):
    - `SupportPostgresOutboxTransactionFactory` (ленивый `NpgsqlDataSource` со схемой `support,public` + `PostgresOutboxFactory`);
    - `SupportRabbitMqOutboxTransport` (ленивый RabbitMQ-транспорт с publisher confirms, `IAsyncDisposable` + `IDisposable`, автопереподключение);
    - `SupportReadyIntakeProcessorService` (`FOR UPDATE SKIP LOCKED` по `support.intakes`, создание `Ticket`, запись в `support.outbox_messages` через `PostgresEventOutbox.AppendAsync`, планирование `support.telegram_notifications`, публикация `board.changed` в Redis).
  - Подключено в [Host.TicketWorker/Inject.cs](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.TicketWorker/Inject.cs#L303-L315).
- **Host.VoiceWorker:**
  - Удален `NoOpSupportVoiceJobProcessor`.
  - Реализован [PostgresSupportVoiceJobProcessor.cs](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.VoiceWorker/PostgresSupportVoiceJobProcessor.cs) (атомарный lease `LeaseId`, загрузка из MinIO/S3, расшифровка Whisper, переход в `IntakeStatus.Ready`, backoff 5с/30с и уведомление при 3 ошибках).
  - Устранен скрытый пробел DI, пойманный `ValidateOnBuild`: в [Support.Storage.Audio/Inject.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Storage.Audio/Inject.cs#L95-L114) подключена регистрация `IAmazonS3` и `ISupportAudioStorage -> S3SupportAudioStorage`.
- **Host.TelegramWorker:**
  - Удалены `NoOpSupportTelegramUpdateHandler` и `NoOpSupportTelegramNotificationDispatcher`.
  - Реализован [PostgresSupportTelegramHandlers.cs](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.TelegramWorker/PostgresSupportTelegramHandlers.cs) (`PostgresSupportTelegramUpdateHandler` с `/link` SHA-256 и идемпотентным приемом текстовых обращений + `PostgresSupportTelegramNotificationDispatcher` с атомарной арендой и backoff) и подключен в [Host.TelegramWorker/Inject.cs](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.TelegramWorker/Inject.cs#L298-L303).
- **Тесты:** расширен [SupportArchitectureTests.cs](../../backend/services/Support/tests/ProductsFlow.Support.Infrastructure.Tests/SupportArchitectureTests.cs#L169-L189), проверяющий `ValidateOnBuild` и резолв реальных продакшн-типов во всех трех воркерах.

---

### [x] P0.3: Устранен цикл HTTP-запросов внутри транзакции БД при checkout в `Order` + батчевый gRPC HTTP/2

**Проблема до рефакторинга:** `CheckoutCommandHandler` удерживал открытую PostgreSQL-транзакцию и row-lock корзины на время N последовательных HTTP/1.1-вызовов к Catalog.

**Что сделано:**
- **Catalog gRPC Batch:** добавлен метод `GetCheckoutQuotesBatch` (1..100 позиций за один HTTP/2 roundtrip, авторизация выполняется один раз на батч) в [catalog_quote.proto](../../backend/services/Catalog/src/Core/ProductsFlow.Catalog.Contracts/Grpc/catalog_quote.proto#L7-L23) и реализован в [CatalogQuoteGrpcService.cs](../../backend/services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.Api/Grpc/CatalogQuoteGrpcService.cs#L53-L99).
- **Order Application:**
  - В [ICheckoutQuoteProvider.cs](../../backend/services/Order/src/Core/ProductsFlow.Order.Application/Abstractions/ICheckoutQuoteProvider.cs) добавлены `CheckoutQuoteItem` и пакетный метод `GetUnitPricesKopecksAsync`.
  - [CheckoutCommandHandler.cs](../../backend/services/Order/src/Core/ProductsFlow.Order.Application/Checkout/CheckoutCommandHandler.cs#L55-L215) переведен на 3-фазный цикл:
    1. короткое чтение корзины и проверка идемпотентности с **немедленным закрытием транзакции**;
    2. пакетный сетевой запрос котировок в Catalog **строго вне транзакции БД**;
    3. короткая атомарная write-транзакция с блокировкой корзины, сверкой `CheckoutFingerprint` (при конкурентном изменении корзины выполняется 1 повтор) и фиксацией заказа + outbox саги.
- **Order CatalogClient:**
  - Реализован HTTP/2 gRPC-клиент [GrpcCheckoutQuoteProvider.cs](../../backend/services/Order/src/Infrastructure/ProductsFlow.Order.CatalogClient/GrpcCheckoutQuoteProvider.cs), активируемый при указании `OrderCatalogClient:GrpcAddress` ([OrderCatalogClientOptions.cs](../../backend/services/Order/src/Infrastructure/ProductsFlow.Order.CatalogClient/OrderCatalogClientOptions.cs#L25-L42), [Order.CatalogClient/Inject.cs](../../backend/services/Order/src/Infrastructure/ProductsFlow.Order.CatalogClient/Inject.cs#L38-L99)).
  - В [HttpCheckoutQuoteProvider.cs](../../backend/services/Order/src/Infrastructure/ProductsFlow.Order.CatalogClient/HttpCheckoutQuoteProvider.cs) добавлен ограниченный параллельный батчинг (`MaxDegreeOfParallelism = 8`) и zero-alloc проверка токена через `ReadOnlySpan<char>`.
  - Проброшен `OrderCatalogClient__GrpcAddress` в [Order/helm/order/values.yaml](../../backend/services/Order/helm/order/values.yaml#L33-L34), [deployment-api.yaml](../../backend/services/Order/helm/order/templates/deployment-api.yaml#L88-L93) и добавлен `Catalog.Contracts.csproj` в [Order/Dockerfile](../../backend/services/Order/Dockerfile#L23-L24).
- **Тесты:** в [InMemoryOrderApplicationHarness.cs](../../backend/services/Order/tests/ProductsFlow.Order.Application.Tests/Fakes/InMemoryOrderApplicationHarness.cs) и [CheckoutCommandHandlerTests.cs](../../backend/services/Order/tests/ProductsFlow.Order.Application.Tests/CheckoutCommandHandlerTests.cs#L90) добавлена проверка `Assert.Equal(0, harness.MaxActiveTransactionsDuringQuote)`.

---

### [x] P0.4: Устранен WebSocket-шторм в Identity + Keycloak в `Support`

**Проблема до рефакторинга:** `SupportRealtime` вызывал `ISupportIdentity.ResolveAsync` (Keycloak Token Exchange + `GET /api/v1/users/me`) на каждом событии `board.changed` и каждом 25с heartbeat для каждого подключенного оператора.

**Что сделано:**
- В [SupportRealtime.cs](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.Api/Http/SupportRealtime.cs#L58-L147):
  - На каждом кадре выполняется быстрая локальная проверка JWT (подпись RS256, `exp`, `nbf`, `aud`) через `IAccessTokenVerifier` с кэшированным JWKS (**0 сетевых запросов**); просроченный токен немедленно закрывает сокет (`PolicyViolation`).
  - Живая ревалидация профиля в Identity выполняется строго по расписанию раз в 60-70 секунд (с jitter `0..10s` против thundering herd).
- В [SupportIdentityGateway.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Infrastructure/Identity/SupportIdentityGateway.cs#L17-L135) добавлен Singleton-кэш `SupportIdentityResolutionCache` (TTL 15с, ключ по SHA-256 хэшу токена без хранения сырого JWT, Single-Flight coalescing, лимит 4096 записей, ошибки не кэшируются, локальная проверка JWT выполняется до кэша), зарегистрирован в [SupportInfrastructure.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Infrastructure/SupportInfrastructure.cs#L332).
- **Тесты:** добавлен `SupportRealtimeVerifiesJwtLocallyOnBurstAndRevalidatesProfilePeriodically` в [SupportWorkersUnitTests.cs](../../backend/services/Support/tests/ProductsFlow.Support.Infrastructure.Tests/SupportWorkersUnitTests.cs#L188-L219), подтверждающий 0 вызовов Identity на burst из 10 событий `board.changed`, 1 вызов после интервала 75с и мгновенное закрытие при истечении JWT.

---

## 3. Выполненные задачи P1 (обязательно для highload)

### [x] P1.1: Платформенный HTTP Circuit Breaker + Exponential Backoff с Full Jitter

- Создана общая zero-dependency подсистема устойчивости в `ProductsFlow.Kernel.Platform/Resilience/`:
  - [CircuitBreakerState.cs](../../backend/libs/ProductsFlow.Kernel.Platform/Resilience/CircuitBreakerState.cs) (`Closed`, `Open`, `HalfOpen`);
  - [ProductsFlowHttpResilienceOptions.cs](../../backend/libs/ProductsFlow.Kernel.Platform/Resilience/ProductsFlowHttpResilienceOptions.cs);
  - [ProductsFlowCircuitBreaker.cs](../../backend/libs/ProductsFlow.Kernel.Platform/Resilience/ProductsFlowCircuitBreaker.cs) с OpenTelemetry-метриками `http.resilience.circuit_breaker.transitions`, `http.resilience.circuit_breaker.rejected`, `http.resilience.retries` в `Meter("ProductsFlow.Http.Resilience")`;
  - [ProductsFlowHttpResilienceHandler.cs](../../backend/libs/ProductsFlow.Kernel.Platform/Resilience/ProductsFlowHttpResilienceHandler.cs) (fail-fast при `Open`, ретраи идемпотентных запросов с Exponential Backoff + Full Jitter и учетом `Retry-After` при `5xx`, `408`, `429`, сетевых сбоях).
- Подключено на все продакшн-клиенты:
  - [Catalog.IdentityClient/Inject.cs](../../backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/Inject.cs) (`catalog-identity`, `catalog-keycloak-exchange`);
  - [Catalog.Search/Inject.cs](../../backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/Inject.cs) (`catalog-opensearch`);
  - [Order.CatalogClient/Inject.cs](../../backend/services/Order/src/Infrastructure/ProductsFlow.Order.CatalogClient/Inject.cs) (`order-catalog`);
  - [Identity.Keycloak/Inject.cs](../../backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Keycloak/Inject.cs) (`identity-keycloak-admin`);
  - [Support.Storage.Audio/Inject.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Storage.Audio/Inject.cs) (`support-whisper`), [Support.Telegram/Inject.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Telegram/Inject.cs) (`support-telegram`), [Support.IdentityClient/Inject.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.IdentityClient/Inject.cs) (`support-identity-client`), [SupportInfrastructure.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Infrastructure/SupportInfrastructure.cs) (`support-identity`, `support-keycloak-exchange`).

---

### [x] P1.2: Response Compression (Brotli/Gzip), Rate Limiting и Kestrel Hardening во всех 5 `Host.Api`

- В `ProductsFlow.Observability/Hardening/` добавлены [ProductsFlowWebHardeningOptions.cs](../../backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowWebHardeningOptions.cs) и [ProductsFlowWebHardeningExtensions.cs](../../backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowWebHardeningExtensions.cs):
  - сжатие Brotli + Gzip (`CompressionLevel.Fastest`, `EnableForHttps = true`, без `application/grpc`);
  - глобальный per-IP Fixed Window Rate Limiter (`429 Too Many Requests` + `Retry-After: 60` + RFC 9457 JSON `rate_limit_exceeded`) с автоматическим обходом `/health/*` и `/metrics`.
- Подключено во все 5 веб-хостов:
  - [Catalog.Host.Api/Inject.cs](../../backend/services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.Api/Inject.cs);
  - [Identity.Host.Api/Inject.cs](../../backend/services/Identity/src/Hosts/ProductsFlow.Identity.Host.Api/Inject.cs) + Kestrel hardening (`AddServerHeader = false`, `MaxRequestBodySize = 1 MiB`) в [Identity.Host.Api/Program.cs](../../backend/services/Identity/src/Hosts/ProductsFlow.Identity.Host.Api/Program.cs);
  - [Order.Host.Api/Inject.cs](../../backend/services/Order/src/Hosts/ProductsFlow.Order.Host.Api/Inject.cs);
  - [Inventory.Host.Api/Inject.cs](../../backend/services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.Api/Inject.cs) + Kestrel hardening в [Inventory.Host.Api/Program.cs](../../backend/services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.Api/Program.cs);
  - [Support.Host.Api/Inject.cs](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.Api/Inject.cs) + `AddServerHeader = false` в [Support.Host.Api/Program.cs](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.Api/Program.cs).

---

### [x] P1.3: Кэш `/api/v1/users/me` с Single-Flight и мгновенной инвалидацией в `Identity`

- Добавлены [IIdentityProfileCacheInvalidator.cs](../../backend/services/Identity/src/Core/ProductsFlow.Identity.Application/Abstractions/IIdentityProfileCacheInvalidator.cs) и [CachedIdentityProfileReader.cs](../../backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Infrastructure/Profile/CachedIdentityProfileReader.cs) (TTL 30с, Single-Flight coalescing, лимит 10 000 записей, ошибки БД не кэшируются).
- Подключена немедленная инвалидация при изменении статуса пользователя в [RequestDeactivationCommandHandler.cs](../../backend/services/Identity/src/Core/ProductsFlow.Identity.Application/Deactivation/RequestDeactivationCommandHandler.cs) и [RequestReactivationCommandHandler.cs](../../backend/services/Identity/src/Core/ProductsFlow.Identity.Application/Reactivation/RequestReactivationCommandHandler.cs), зарегистрировано в [Identity.Infrastructure/Inject.cs](../../backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Infrastructure/Inject.cs#L38-L49).

---

### [x] P1.4: Исправление N+1 в `Inventory` и keyset-батчинг удаления пользователей в `Support`

- **Inventory:** в [PostgresReservationRepository.cs](../../backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Infrastructure/Repositories/PostgresReservationRepository.cs#L95-L127) `ClaimExpiredAsync` переведен с N+1 запросов под `FOR UPDATE` на один батчевый `SELECT` по всем `orderIds` с группировкой строк в памяти.
- **Support:** в [ApplySupportUserDeletion.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Infrastructure/Privacy/ApplySupportUserDeletion.cs#L40-L85) неограниченный `.ToListAsync()` заменен на keyset-пакеты по 100 тикетов (`row.Id.CompareTo(cursor) > 0`, `Take(100)`) с поэтапной фиксацией `SaveChangesAsync` и `outbox.AppendAsync`.

---

### [x] P1.5: Hot-reload секретов Keycloak в `Identity.Keycloak`

- [KeycloakAccountRevoker.cs](../../backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Keycloak/KeycloakAccountRevoker.cs) и [Identity.Keycloak/Inject.cs](../../backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Keycloak/Inject.cs) переведены с замороженного снимка `options` на `IHttpClientFactory` + `IOptionsMonitor<KeycloakRevocationOptions>`. Ротация `RevocationClientSecret` / `Authority` применяется без рестарта подов, а некорректная конфигурация переводит клиент в fail-closed `KeycloakRevocationFailure.AccessDenied`.

---

### [x] P1.6: Structured JSON Console Logging по умолчанию для всех 22 хостов

- В [ProductsFlowObservabilityOptions.cs](../../backend/libs/ProductsFlow.Observability.Core/ProductsFlowObservabilityOptions.cs#L67-L75) добавлен флаг `UseJsonConsoleLogging = true`.
- В [ProductsFlow.Observability.Core/Inject.cs](../../backend/libs/ProductsFlow.Observability.Core/Inject.cs#L125-L136) подключен `AddJsonConsole` (UTC ISO-8601 + Scopes) и подписка OTel-метрик на `ProductsFlow.Http.Resilience`.

---

## 4. Обновленное соответствие `highload_architecture.md`

| Требование `highload_architecture.md` | Статус ДО | Статус ПОСЛЕ (P0 + P1) |
| :--- | :---: | :---: |
| **§4.1 / §9 Circuit Breaker** | Отсутствует | **Выполнено** (`ProductsFlowCircuitBreaker` + OTel-метрики на всех HTTP-клиентах) |
| **§4.1 / §9 Retry с Exponential Backoff + Jitter** | Частично | **Выполнено** (`ProductsFlowHttpResilienceHandler` + брокеры/Outbox) |
| **§8 Gzip/Brotli сжатие ответов API** | Отсутствует | **Выполнено** (все 5 `Host.Api`) |
| **Защита периметра (Rate Limiting)** | Отсутствует | **Выполнено** (per-IP Fixed Window + RFC 9457 `429` на всех 5 `Host.Api`, обход `/health/*` и `/metrics`) |
| **§4.3 Async by Default / Hot Path** | Частично | **Значительно улучшено** (`Order -> Catalog` вынесен из транзакции БД + HTTP/2 batch gRPC; убран WebSocket-шторм `Support -> Identity+Keycloak`) |
| **§4.4 / §8 Кэширование + Stampede Prevention** | Только `Catalog.Search` | **Расширено** (`Catalog.Search`, `JwksAccessTokenVerifier`, `Identity /users/me` с мгновенной инвалидацией, `SupportIdentityGateway` SHA-256 Single-Flight) |
| **§8 Пагинация вместо выгрузки всего** | Почти выполнено | **Выполнено** (`ApplySupportUserDeletion` переведен на keyset-батчинг по 100 тикетов) |
| **§10 Structured JSON Logging** | Только при OTLP | **Выполнено** (`AddJsonConsole` по умолчанию во всех 22 хостах) |
| **§9 Redundancy / Multi-AZ & Helm** | Частично (сломанные Helm) | **Улучшено** (полные Helm-чарты `Inventory`/`Support`; `topologySpreadConstraints` и Telegram Webhook остаются в P2) |
| **§11.6 Нагрузочное тестирование в CI/CD** | Отсутствует | **Запланировано в P2** (`k6`/`NBomber` + стадия в `Jenkinsfile`) |

---

## 5. Результаты тестирования и сборки

Все проекты собраны и проверены с флагами `-p:GenerateDocumentationFile=true -warnaserror`:

| Тестовый проект | Результат |
| :--- | :---: |
| `ProductsFlow.Catalog.Infrastructure.Tests` | **101 / 101 PASSED** |
| `ProductsFlow.Identity.Application.Tests` | **3 / 3 PASSED** |
| `ProductsFlow.Identity.Infrastructure.Tests` (вкл. 4 новых теста [IdentityHighloadP1Tests.cs](../../backend/services/Identity/tests/ProductsFlow.Identity.Infrastructure.Tests/IdentityHighloadP1Tests.cs)) | **18 / 18 PASSED** |
| `ProductsFlow.Order.Application.Tests` (вкл. `MaxActiveTransactionsDuringQuote == 0`) | **11 / 11 PASSED** |
| `ProductsFlow.Order.Infrastructure.Tests` | **79 / 79 PASSED** |
| `ProductsFlow.Inventory.Infrastructure.Tests` (вкл. проверку всех 11 Helm-шаблонов) | **23 / 23 PASSED** |
| `ProductsFlow.Support.Infrastructure.Tests` (вкл. проверку 11 Helm-шаблонов, реальных воркеров и WebSocket-теста) | **21 / 21 PASSED** |
| `ProductsFlow.Support.Domain.Tests` | **11 / 11 PASSED** |
| `ProductsFlow.Support.Application.Tests` | **4 / 4 PASSED** |
| `ProductsFlow.Infrastructure.IntegrationTests` (сборка) | **0 предупреждений, 0 ошибок** |

---

## 6. Оставшийся бэклог (P2)

- [ ] **P2.1:** Добавить `topologySpreadConstraints` во все Helm-чарты (`Catalog`, `Identity`, `Order`, `Inventory`, `Support` воркеры).
- [ ] **P2.2:** Перевести `Support.Host.TelegramWorker` с long-polling (`replicas: 1`, `Recreate`) на Telegram Webhook с горизонтальным масштабированием.
- [ ] **P2.3:** Явно задать параметры пула соединений в `SupportDbContext` и `MongoInventoryReadModelStore` (`MaxConnectionPoolSize`, `ConnectTimeout`, `SocketTimeout`).
- [ ] **P2.4:** Добавить набор нагрузочных тестов (`k6` или `NBomber`) для критических сценариев (`Catalog` search/list, `Order` checkout, `Inventory` reserve/read, `Identity` `/users/me`) и интегрировать smoke-load стадию + SLO-пороги (`P99 < 100ms`, `error rate < 0.5%`) в `Jenkinsfile`.
