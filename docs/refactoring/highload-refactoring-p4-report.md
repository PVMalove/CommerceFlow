# Отчет по Highload-рефакторингу ProductsFlow: закрытие P4

- **Дата выполнения:** 2026-11-29
- **Предыдущие этапы:** [baseline](./highload-review-before-refactoring.md), [P0 + P1](./highload-refactoring-p0-p1-report.md), [P2](./highload-refactoring-p2-report.md), [P3](./highload-refactoring-p3-report.md)
- **Сводный чек-лист выкатки:** [production-rollout-checklist.md](./production-rollout-checklist.md)
- **Область:** 5 микросервисов (**Catalog**, **Identity**, **Order**, **Inventory**, **Support**) + общие библиотеки `backend/libs/` (**Payment** исключен)
- **Статус верификации:** **290 / 290 тестов PASSED**, сборка с `-p:GenerateDocumentationFile=true -warnaserror` без предупреждений и ошибок.

---

## 1. Выполненные задачи P4

### [x] P4.1: Батчевая очистка (Retention/Pruning) служебных очередей и Outbox в БД

**Было:** обработанные строки `outbox_messages` и `support.telegram_webhook_updates` (`published_at IS NOT NULL`, `processed_at IS NOT NULL`) накапливались бесконечно, что при длительном аптайме под высоким RPS приводит к раздуванию таблиц и деградации индексов/autovacuum.

**Сделано:**
- Контракты в `ProductsFlow.Kernel.Platform`: [OutboxRetentionOptions.cs](../../backend/libs/ProductsFlow.Kernel.Platform/Outbox/OutboxRetentionOptions.cs) (`Enabled = true`, `RetentionDays = 7`, `BatchSize = 1000`, `MaxBatchesPerRun = 10`, `IntervalMinutes = 15`) и [IOutboxRetentionPruner.cs](../../backend/libs/ProductsFlow.Kernel.Platform/Outbox/IOutboxRetentionPruner.cs).
- Lock-free реализации очистки:
  - PostgreSQL: [PostgresOutboxRetentionPruner.cs](../../backend/libs/ProductsFlow.Persistence.Postgres/Outbox/PostgresOutboxRetentionPruner.cs) (CTE + `FOR UPDATE SKIP LOCKED` + `LIMIT @batchSize`).
  - MS SQL Server: [SqlServerOutboxRetentionPruner.cs](../../backend/libs/ProductsFlow.Persistence.SqlServer/Outbox/SqlServerOutboxRetentionPruner.cs) (`DELETE TOP (@batchSize) ... WITH (ROWLOCK, READPAST)`).
  - Support Telegram Webhook: `PruneProcessedAsync` в [SupportTelegramWebhookStore.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Persistence.Postgres/SupportTelegramWebhookStore.cs) + адаптер [SupportTelegramWebhookRetentionPruner.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Persistence.Postgres/SupportTelegramWebhookRetentionPruner.cs).
- Единый фоновый сервис [OutboxRetentionCleanupService.cs](../../backend/libs/ProductsFlow.Observability.Core/Maintenance/OutboxRetentionCleanupService.cs) и расширение [OutboxRetentionExtensions.cs](../../backend/libs/ProductsFlow.Observability.Core/Maintenance/OutboxRetentionExtensions.cs) с OpenTelemetry-метрикой `outbox.retention.pruned_rows` в метре `ProductsFlow.Outbox.Retention` (подписан в [Observability.Core/Inject.cs](../../backend/libs/ProductsFlow.Observability.Core/Inject.cs)).
- Подключено во все **6** воркер-хостов очередей:
  - [Catalog.Host.OutboxWorker/Inject.cs](../../backend/services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.OutboxWorker/Inject.cs)
  - [Identity.Host.OutboxWorker/Inject.cs](../../backend/services/Identity/src/Hosts/ProductsFlow.Identity.Host.OutboxWorker/Inject.cs)
  - [Order.Host.OutboxWorker/Inject.cs](../../backend/services/Order/src/Hosts/ProductsFlow.Order.Host.OutboxWorker/Inject.cs)
  - [Inventory.Host.OutboxWorker/Inject.cs](../../backend/services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.OutboxWorker/Inject.cs)
  - [Support.Host.TicketWorker/Inject.cs](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.TicketWorker/Inject.cs)
  - [Support.Host.TelegramWorker/Inject.cs](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.TelegramWorker/Inject.cs)

### [x] P4.2: Дифференцированные политики Rate Limiting для тяжёлых эндпоинтов

**Было:** единый глобальный лимит `600 req/min` на IP распространялся одинаково и на кэшируемую витрину, и на дорогие операции (`checkout`, поиск, загрузка медиа/голоса).

**Сделано:**
- Созданы именованные политики [ProductsFlowRateLimitPolicies.cs](../../backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowRateLimitPolicies.cs) (`strict-write`, `search`, `upload`, `webhook`), параметры в [ProductsFlowWebHardeningOptions.cs](../../backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowWebHardeningOptions.cs) (`60 / 120 / 30 / 300 req/min` per IP) и регистрация в [ProductsFlowWebHardeningExtensions.cs](../../backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowWebHardeningExtensions.cs) поверх proxy-aware `ForwardedHeaders`.
- Политики навешаны через `.RequireRateLimiting(...)`:
  - `strict-write`: [CheckoutEndpoint.cs](../../backend/services/Order/src/Hosts/ProductsFlow.Order.Host.Api/Endpoints/Orders/Checkout/CheckoutEndpoint.cs), [RequestDeactivationEndpoint.cs](../../backend/services/Identity/src/Hosts/ProductsFlow.Identity.Host.Api/Endpoints/Deactivation/RequestDeactivation/RequestDeactivationEndpoint.cs);
  - `search`: [SearchProductsEndpoint.cs](../../backend/services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.Api/Endpoints/Search/SearchProducts/SearchProductsEndpoint.cs);
  - `upload`: [UpsertProductImageEndpoint.cs](../../backend/services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.Api/Endpoints/Images/UpsertProductImage/UpsertProductImageEndpoint.cs), [SupportIntakeEndpoints.cs](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.Api/Endpoints/Intakes/SupportIntakeEndpoints.cs) (`AcceptVoiceIntakeEndpoint`);
  - `webhook`: [ReceiveTelegramWebhookEndpoint.cs](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.Api/Endpoints/Telegram/ReceiveTelegramWebhookEndpoint.cs).

### [x] P4.3: Актуализация `backend/README.md` и единый Production Rollout Runbook

- Обновлён [backend/README.md](../../backend/README.md): отражён перенос `Support` (5 из 6 сервисов), добавлены `loadtests/k6/`, `observability/` и секция 4.5 по highload-фундаменту платформы (P0–P4).
- Создан единый чек-лист прод-выкатки [production-rollout-checklist.md](./production-rollout-checklist.md) со всеми внешними шагами из P0–P4 (`helm lint`, `k6`, `setWebhook`, секреты read-replicas, `PrometheusRule`, Grafana, `ForwardLimit`, `OutboxRetention`).

---

## 2. Тесты P4 и сводка прогона

| Проверка | Файл |
| :--- | :--- |
| Дифференцированные политики Rate Limiting (`strict-write`, `upload` vs общий глобальный лимит), логика `OutboxRetentionCleanupService` (`RetentionDays`, `BatchSize`, `MaxBatchesPerRun`, `Enabled`) | [IdentityHighloadP4Tests.cs](../../backend/services/Identity/tests/ProductsFlow.Identity.Infrastructure.Tests/IdentityHighloadP4Tests.cs) |
| Регистрация `IOutboxRetentionPruner` и `OutboxRetentionCleanupService` в `Host.TicketWorker` и `Host.TelegramWorker`, актуальность `backend/README.md` | [SupportHighloadP4Tests.cs](../../backend/services/Support/tests/ProductsFlow.Support.Infrastructure.Tests/SupportHighloadP4Tests.cs) |

| Тестовый проект | Результат |
| :--- | :---: |
| `Catalog.Infrastructure.Tests` | **103 / 103** |
| `Identity.Application.Tests` | **3 / 3** |
| `Identity.Infrastructure.Tests` | **23 / 23** |
| `Order.Application.Tests` | **11 / 11** |
| `Order.Infrastructure.Tests` | **81 / 81** |
| `Inventory.Infrastructure.Tests` | **24 / 24** |
| `Support.Infrastructure.Tests` | **30 / 30** |
| `Support.Domain.Tests` | **11 / 11** |
| `Support.Application.Tests` | **4 / 4** |
| `Infrastructure.IntegrationTests` (сборка) | **0 предупреждений, 0 ошибок** |
