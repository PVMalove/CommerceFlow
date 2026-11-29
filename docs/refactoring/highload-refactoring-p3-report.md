# Отчет по Highload-рефакторингу ProductsFlow: закрытие P3

- **Дата выполнения:** 2026-11-29
- **Предыдущие этапы:** [baseline до рефакторинга](./highload-review-before-refactoring.md), [отчет P0 + P1](./highload-refactoring-p0-p1-report.md), [отчет P2](./highload-refactoring-p2-report.md)
- **Область:** 5 микросервисов (**Catalog**, **Identity**, **Order**, **Inventory**, **Support**) + общие библиотеки `backend/libs/` (**Payment** исключен)
- **Статус верификации:** **286 / 286 тестов PASSED**, сборка с `-p:GenerateDocumentationFile=true -warnaserror` без предупреждений и ошибок.

---

## 1. Выполненные задачи P3

### [x] P3.1: Proxy-aware Rate Limiting (`ForwardedHeaders`) с защитой от IP spoofing

**Было:** глобальный per-IP Rate Limiter в `ProductsFlowWebHardeningExtensions` опирался на `Connection.RemoteIpAddress`, но `UseForwardedHeaders()` не был подключен ни в одном `Host.Api`. За Kubernetes NGINX Ingress все клиенты приходили с IP Ingress-пода и попадали в один общий лимит (`429`).

**Сделано:**
- [ProductsFlowWebHardeningOptions.cs](../../backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowWebHardeningOptions.cs): добавлены параметры `EnableForwardedHeaders = true`, `ForwardLimit = 1`, `KnownProxyNetworks` (по умолчанию RFC 1918 `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16` + loopback `127.0.0.0/8`, `::1/128`).
- [ProductsFlowWebHardeningExtensions.cs](../../backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowWebHardeningExtensions.cs): `ForwardedHeadersMiddleware` (`X-Forwarded-For` + `X-Forwarded-Proto`) конфигурируется через `KnownIPNetworks`/`KnownProxies` и запускается строго **до** `UseRateLimiter()` во всех 5 `Host.Api`. `ForwardLimit = 1` отбрасывает поддельные левые IP в цепочке `X-Forwarded-For: spoofed, real`.

### [x] P3.2: Кэширование Identity в `Catalog` + межподовая инвалидация кэша `/users/me` в `Identity`

**Было:**
1. `Catalog` `HttpIdentityGateway` выполнял синхронный Keycloak Token Exchange + `GET /api/v1/users/me` на каждом авторизованном запросе.
2. `Identity` `CachedIdentityProfileReader` хранил кэш только в локальной памяти пода: при 2+ репликах блокировка пользователя на поде A не сбрасывала кэш на поде B до истечения TTL (30с).

**Сделано:**
- **Catalog:**
  - [CatalogIdentityResolutionCache.cs](../../backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/CatalogIdentityResolutionCache.cs): Single-Flight кэш по SHA-256 хэшу токена (сырой JWT не хранится, TTL по умолчанию 15с, лимит 4096 записей, настраивается через [CatalogIdentityClientOptions.cs](../../backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/CatalogIdentityClientOptions.cs), `CacheTtlSeconds = 0` отключает кэш). Кэшируются только успешные активные профили; отказы и неактивные пользователи не кэшируются.
  - Подключен в [HttpIdentityGateway.cs](../../backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/HttpIdentityGateway.cs) и [Catalog.IdentityClient/Inject.cs](../../backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/Inject.cs).
- **Identity:**
  - [IIdentityProfileInvalidationPublisher.cs](../../backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Infrastructure/Profile/IIdentityProfileInvalidationPublisher.cs), [PostgresIdentityProfileInvalidationPublisher.cs](../../backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Infrastructure/Profile/PostgresIdentityProfileInvalidationPublisher.cs) и [PostgresIdentityProfileInvalidationListener.cs](../../backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Infrastructure/Profile/PostgresIdentityProfileInvalidationListener.cs): межподовая рассылка инвалидации через PostgreSQL `LISTEN/NOTIFY` на канале `identity_profile_cache_invalidation` (без новых инфраструктурных зависимостей, неблокирующий bounded channel `1024`, fail-open и автопереподключение с backoff 1..30с).
  - В [CachedIdentityProfileReader.cs](../../backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Infrastructure/Profile/CachedIdentityProfileReader.cs) разделены `Invalidate(userId)` (локальный сброс + broadcast) и `InvalidateLocal(userId)` (только локальный сброс при получении `NOTIFY`, без цикла). Подключено в [Identity.Infrastructure/Inject.cs](../../backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Infrastructure/Inject.cs).

### [x] P3.3: HTTP-кэширование (`Cache-Control`, `ETag`, `304 Not Modified`) для `Catalog` и `Inventory`

- Создан общий RFC 9110 помощник [HttpCacheHeaders.cs](../../backend/libs/ProductsFlow.Observability/Hardening/HttpCacheHeaders.cs): слабый `ETag` (`W/"..."`), слабое сравнение `If-None-Match` (`304 Not Modified`), `Cache-Control` + `Vary`. При `varyByAuthorization: true` наличие заголовка `Authorization` принудительно выставляет `private, no-store` (защита черновиков/приватных товаров от публичного кэширования в CDN).
- Подключено на 6 горячих read-эндпоинтов:
  - **Catalog:** [GetProductEndpoint.cs](../../backend/services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.Api/Endpoints/Products/GetProduct/GetProductEndpoint.cs) и [GetProductCardEndpoint.cs](../../backend/services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.Api/Endpoints/Cards/GetProductCard/GetProductCardEndpoint.cs) (`public, max-age=30, stale-while-revalidate=60` для анонимных; `private, no-store` при `Authorization`);
  - **Catalog витрина/поиск:** [ListProductsEndpoint.cs](../../backend/services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.Api/Endpoints/Products/ListProducts/ListProductsEndpoint.cs), [ListProductCardsEndpoint.cs](../../backend/services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.Api/Endpoints/Cards/ListProductCards/ListProductCardsEndpoint.cs), [SearchProductsEndpoint.cs](../../backend/services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.Api/Endpoints/Search/SearchProducts/SearchProductsEndpoint.cs) (`public, max-age=15, stale-while-revalidate=30`);
  - **Inventory:** [GetStockEndpoint](../../backend/services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.Api/Endpoints/Stock/StockEndpoints.cs) (`public, max-age=5, stale-while-revalidate=15`, `ETag` по `ProductId`, остаткам и `ProjectionVersion`).

### [x] P3.4: Observability-as-Code (`PrometheusRule` + Grafana RED/USE дашборд)

- Во все 5 Helm-чартов добавлен шаблон `templates/prometheusrule.yaml` (`monitoring.coreos.com/v1`, включается флагом `observability.prometheusRule.enabled` в `values.yaml`) с SLO-алертами из `highload_architecture.md` §10 (`Catalog` P99 < 100ms, Search P99 < 200ms, `Order` checkout > 99.5%, 5xx < 0.5%, Circuit Breaker `open`, 429 spike):
  - [Catalog prometheusrule.yaml](../../backend/services/Catalog/helm/catalog/templates/prometheusrule.yaml)
  - [Identity prometheusrule.yaml](../../backend/services/Identity/helm/identity/templates/prometheusrule.yaml)
  - [Order prometheusrule.yaml](../../backend/services/Order/helm/order/templates/prometheusrule.yaml)
  - [Inventory prometheusrule.yaml](../../backend/services/Inventory/helm/inventory/templates/prometheusrule.yaml)
  - [Support prometheusrule.yaml](../../backend/services/Support/helm/support/templates/prometheusrule.yaml)
- Создан единый импортируемый дашборд [productsflow-highload-slo-dashboard.json](../../backend/observability/grafana/productsflow-highload-slo-dashboard.json) (RED + Resilience + 429 + .NET Runtime GC/ThreadPool USE) и инструкция [observability/README.md](../../backend/observability/README.md).

### [x] P3.5: Поддержка PostgreSQL Read-Replicas (R/W split) в `Identity`, `Order` и `Support`

- **Identity:** `ReadOnlyConnectionString` в [IdentityPostgresOptions.cs](../../backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Persistence.Postgres/IdentityPostgresOptions.cs), выделенный пул [IdentityReadOnlyDataSource.cs](../../backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Persistence.Postgres/IdentityReadOnlyDataSource.cs) (с автоматическим fallback на primary) и маршрутизация [PostgresIdentityProfileReader.cs](../../backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Infrastructure/Profile/PostgresIdentityProfileReader.cs) на read-replica.
- **Order:** `ReadOnlyConnectionString` в [OrderPostgresOptions.cs](../../backend/services/Order/src/Infrastructure/ProductsFlow.Order.Persistence.Postgres/OrderPostgresOptions.cs), [OrderReadOnlyDataSource.cs](../../backend/services/Order/src/Infrastructure/ProductsFlow.Order.Persistence.Postgres/OrderReadOnlyDataSource.cs), read-only порт [IOrderReadStore.cs](../../backend/services/Order/src/Core/ProductsFlow.Order.Application/Abstractions/IOrderReadStore.cs) / [PostgresOrderReadStore.cs](../../backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Repositories/PostgresOrderReadStore.cs) и чтение в [GetOrderQueryHandler.cs](../../backend/services/Order/src/Core/ProductsFlow.Order.Application/Orders/Queries/GetOrderQueryHandler.cs) без открытия write-транзакции.
- **Support:** `ReadOnlyConnectionString` в [Support.Persistence.Postgres/Inject.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Persistence.Postgres/Inject.cs), `OpenReadOnlyConnectionAsync` в [SupportPostgresConnectionFactory.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Persistence.Postgres/SupportPostgresConnectionFactory.cs), [SupportReadOnlyDbContextFactory.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Infrastructure/Persistence/SupportReadOnlyDbContextFactory.cs) и маршрутизация read-операций (`ReadBoardAsync`, `ReadHistoryAsync`, `ReadAsync`) в [PostgresSupportTicketStore.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Infrastructure/Tickets/PostgresSupportTicketStore.cs).
- **Helm:** во все 3 чарта (`Identity`, `Order`, `Support`) добавлен опциональный `secrets.dbReadOnlyConnectionStringKey` и проброс `*Postgres__ReadOnlyConnectionString` (`optional: true`) в `deployment-api.yaml`.

---

## 2. Тесты P3 и сводка прогона

| Проверка | Файл |
| :--- | :--- |
| Proxy-aware Rate Limiting (`X-Forwarded-For`), защита от spoofing (`ForwardLimit = 1`), межподовая инвалидация кэша `Identity`, read-replica `Identity` | [IdentityHighloadP3Tests.cs](../../backend/services/Identity/tests/ProductsFlow.Identity.Infrastructure.Tests/IdentityHighloadP3Tests.cs) |
| Single-Flight кэш Identity в `Catalog` (активные vs ошибки/неактивные, TTL, `InvalidateUser`), `HttpCacheHeaders` (`Cache-Control`, `ETag`, `304`, защита `Authorization`) | [CatalogHighloadP3Tests.cs](../../backend/services/Catalog/tests/ProductsFlow.Catalog.Infrastructure.Tests/CatalogHighloadP3Tests.cs) |
| Read-replica `OrderReadOnlyDataSource` и чтение `GetOrderQueryHandler` через `IOrderReadStore` без write-транзакции | [OrderHighloadP3Tests.cs](../../backend/services/Order/tests/ProductsFlow.Order.Infrastructure.Tests/OrderHighloadP3Tests.cs) |
| `PrometheusRule` во всех 5 Helm-чартах, валидный Grafana JSON-дашборд, read-replica `Support` и Helm-проброс для `Identity`/`Order`/`Support` | [SupportHighloadP3Tests.cs](../../backend/services/Support/tests/ProductsFlow.Support.Infrastructure.Tests/SupportHighloadP3Tests.cs) |

| Тестовый проект | Результат |
| :--- | :---: |
| `Catalog.Infrastructure.Tests` | **103 / 103** |
| `Identity.Application.Tests` | **3 / 3** |
| `Identity.Infrastructure.Tests` | **21 / 21** |
| `Order.Application.Tests` | **11 / 11** |
| `Order.Infrastructure.Tests` | **81 / 81** |
| `Inventory.Infrastructure.Tests` | **24 / 24** |
| `Support.Infrastructure.Tests` | **28 / 28** |
| `Support.Domain.Tests` | **11 / 11** |
| `Support.Application.Tests` | **4 / 4** |
| `Infrastructure.IntegrationTests` (сборка) | **0 предупреждений, 0 ошибок** |

---

## 3. Что проверить/включить при выкатке в кластер

1. **Helm lint / template:** CLI `helm` в текущем окружении отсутствует; корректность шаблонов `prometheusrule.yaml` и `deployment-api.yaml` проверит стадия `Helm Lint & Template Check` в Jenkins.
2. **Активация `PrometheusRule`:** включить `observability.prometheusRule.enabled: true` и задать `labels` (например, `release: kube-prometheus-stack`) в окружениях с установленным Prometheus Operator, а также импортировать [productsflow-highload-slo-dashboard.json](../../backend/observability/grafana/productsflow-highload-slo-dashboard.json) в Grafana.
3. **Read-Replicas:** при появлении реплик PostgreSQL добавить ключ `read-only-connection-string` в runtime-секреты БД и указать `secrets.dbReadOnlyConnectionStringKey` в `values-prod.yaml` для `Identity`, `Order` и `Support`.
4. **Прокси-цепочка Ingress/CDN:** если перед NGINX Ingress стоит внешний балансировщик (L7 proxy/CDN), увеличить `WebHardening:ForwardLimit` (например, до `2`) и при необходимости дополнить `WebHardening:KnownProxyNetworks`.
