# Отчёт по реализации Storefront (`storefront-api`, `bff-spec.md`) и Phase 2 в рамках Highload-рефакторинга

Дата: `2026-11-29`  
Спецификация: [`docs/architecture/bff-spec.md`](../architecture/bff-spec.md)  
Ограничение объёма: микросервис `Payment` не изменялся.

---

## 1. Итоги проверки

- **Полная сборка решения `backend/ProductsFlow.sln`** (`dotnet build -p:GenerateDocumentationFile=true -warnaserror`, включая `ProductsFlow.Infrastructure.IntegrationTests`): **0 ошибок, 0 предупреждений** (все 95 проектов).
- **Тестовый прогон** (15 не-Docker тестовых сборок по `Storefront`, `Catalog`, `Identity`, `Order`, `Inventory`, `Support`, `Domains.Tests`): **461 из 461 тестов PASSED** (`0` провалов, `0` пропусков), в том числе:
  - `ProductsFlow.Storefront.Tests`: **28 / 28** (wire-кодек `GrpcRichStatus`, транслятор ошибок, проектор `BffProtoMapper`, AES-256-GCM + ротация ключей, 5% `BffRetryBudget`, правила подписанных URL, in-process Kestrel-тесты `/api/web/v1` и `/api/ios/v1`, отказ Redis, обогащение корзины с деградацией, `ValidateOnBuild`, проверка Helm/Dockerfile/CI/k6/Keycloak).
  - `ProductsFlow.Order.Application.Tests`: **13 / 13** (включая `OrderCheckoutV2Tests`).
  - `ProductsFlow.Order.Infrastructure.Tests`: **84 / 84** (включая `OrderBffPhase2Tests`: Single-Flight Token Exchange V2 `order-api → checkout-quote`, lock-free `PostgresOrderIdempotencyRetentionPruner`, Helm gRPC `8081` в `Order` и `Identity`, наличие `storefront-api` в Grafana).
  - `ProductsFlow.Catalog.Infrastructure.Tests`: **103 / 103**.
  - `ProductsFlow.Identity.Infrastructure.Tests`: **23 / 23**.
  - `ProductsFlow.Support.Infrastructure.Tests`: **30 / 30**.

---

## 2. Реализованные компоненты

### 2.1. Общие gRPC-контракты и Rich Error Model
- [`ProductsFlow.Contracts.Grpc`](../../backend/libs/ProductsFlow.Contracts.Grpc/ProductsFlow.Contracts.Grpc.csproj): [`money.proto`](../../backend/libs/ProductsFlow.Contracts.Grpc/Proto/money.proto) и [`GrpcRichStatus.cs`](../../backend/libs/ProductsFlow.Contracts.Grpc/GrpcRichStatus.cs).
- Контракты сервисов: [`catalog_read.proto`](../../backend/services/Catalog/src/Core/ProductsFlow.Catalog.Contracts/Grpc/catalog_read.proto), [`identity_profile.proto`](../../backend/services/Identity/src/Core/ProductsFlow.Identity.Contracts/Grpc/identity_profile.proto), [`order_customer.proto`](../../backend/libs/ProductsFlow.Order.Contracts/Grpc/order_customer.proto).

### 2.2. Апстрим gRPC-сервисы (`Catalog`, `Identity`, `Order`) и Helm `:8081`
- **Catalog:** [`CatalogReadGrpcService.cs`](../../backend/services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.Api/Grpc/CatalogReadGrpcService.cs).
- **Identity:** [`IdentityProfileGrpcService.cs`](../../backend/services/Identity/src/Hosts/ProductsFlow.Identity.Host.Api/Grpc/IdentityProfileGrpcService.cs), двухпортовый Kestrel (`8080`/`8081`), `productsflow-bff` в `ProfileAuthorizedParties`, экспонирование `grpc: 8081` (`kubernetes.io/h2c`) в Helm (`values.yaml`, `deployment-api.yaml`, `service-api.yaml`, `networkpolicy.yaml`).
- **Order:**
  - Доменная и БД-версия корзины `cart_version`, [`CheckoutFingerprintV2.cs`](../../backend/services/Order/src/Core/ProductsFlow.Order.Application/Checkout/CheckoutFingerprintV2.cs), [`GetCheckoutQuoteQueryHandler.cs`](../../backend/services/Order/src/Core/ProductsFlow.Order.Application/Checkout/GetCheckoutQuoteQueryHandler.cs), [`GetCheckoutResultQueryHandler.cs`](../../backend/services/Order/src/Core/ProductsFlow.Order.Application/Checkout/GetCheckoutResultQueryHandler.cs), строгий режим v2 в [`CheckoutCommandHandler.cs`](../../backend/services/Order/src/Core/ProductsFlow.Order.Application/Checkout/CheckoutCommandHandler.cs).
  - SQL-миграция [`002_bff_checkout_and_cart_version.sql`](../../backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Migrations/002_bff_checkout_and_cart_version.sql) и версионируемый [`OrderMigrationRunner.cs`](../../backend/services/Order/src/Hosts/ProductsFlow.Order.Host.Migrator/OrderMigrationRunner.cs).
  - Двухступенчатый lock-free pruner [`PostgresOrderIdempotencyRetentionPruner.cs`](../../backend/services/Order/src/Infrastructure/ProductsFlow.Order.Persistence.Postgres/PostgresOrderIdempotencyRetentionPruner.cs) (7d компактизация `request_fingerprint_v2` с сохранением `key_uuid → order_id` + 90d батчевое удаление) в `Order.Host.OutboxWorker`.
  - Token Exchange V2 [`KeycloakOrderCatalogTokenProvider.cs`](../../backend/services/Order/src/Infrastructure/ProductsFlow.Order.CatalogClient/KeycloakOrderCatalogTokenProvider.cs) (`order-api → checkout-quote / aud=catalog-checkout`, Single-Flight кэш, Circuit Breaker, опциональное включение через `OrderCatalogClient:TokenExchange:Enabled`).
  - Внутренний gRPC-сервис [`OrderCustomerGrpcService.cs`](../../backend/services/Order/src/Hosts/ProductsFlow.Order.Host.Api/Grpc/OrderCustomerGrpcService.cs) и экспонирование `grpc: 8081` (`kubernetes.io/h2c`) в Helm `Order`.

### 2.3. Keycloak Realm (раздел 9)
- Обновлён [`productsflow-realm.json`](../../backend/services/Identity/keycloak/productsflow-realm.json) (`bff-access`, `checkout-quote`, `productsflow-web`, `productsflow-ios`, `productsflow-bff`, `catalog-checkout`, `order-api` Token Exchange V2).

### 2.4. Отдельно деплоимый сервис Storefront (`backend/services/Storefront/`, `storefront-api`)
- `ProductsFlow.Storefront.Application`, `ProductsFlow.Storefront.Infrastructure`, `ProductsFlow.Storefront.Host.Api` (OTel `serviceName: "storefront-api"`), `ProductsFlow.Storefront.Tests`.
- Каналы `/api/web/v1` (4 маршрута OIDC PKCE + `__Host-pf_session` + `Origin`/`X-CSRF-Token` + 13 клиентских маршрутов) и `/api/ios/v1` (13 клиентских маршрутов, Bearer JWT + `azp=productsflow-ios`, независимость от Redis).
- [`Dockerfile`](../../backend/services/Storefront/Dockerfile) (`productsflow/storefront-api`), Helm-чарт [`helm/storefront/`](../../backend/services/Storefront/helm/storefront/Chart.yaml), [`ci/Jenkinsfile`](../../backend/services/Storefront/ci/Jenkinsfile), [`backend/loadtests/k6/storefront.js`](../../backend/loadtests/k6/storefront.js).
- Обновлены единый Grafana RED/USE + SLO дашборд [`productsflow-highload-slo-dashboard.json`](../../backend/observability/grafana/productsflow-highload-slo-dashboard.json), [`backend/README.md`](../../backend/README.md) и [`production-rollout-checklist.md`](./production-rollout-checklist.md).

### 2.5. Интеграционные тесты Testcontainers
- [`OrderBffMigrationIntegrationTests.cs`](../../backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OrderBffMigrationIntegrationTests.cs) (PostgreSQL 18: идемпотентный `OrderMigrationRunner`, `carts.cart_version`, `GetByUuidAsync`, 7d компактизация + 90d удаление `idempotency_keys`).
- [`StorefrontRedisIntegrationTests.cs`](../../backend/tests/ProductsFlow.Infrastructure.IntegrationTests/StorefrontRedisIntegrationTests.cs) (Redis 8.2: шифрование AES-256-GCM at rest, одноразовый OIDC state, Single-Flight публичный кэш).
- Сборка `ProductsFlow.Infrastructure.IntegrationTests` зелёная (0 предупреждений, 0 ошибок); запуск требует Docker daemon.
