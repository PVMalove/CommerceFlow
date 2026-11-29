# Отчет по Highload-рефакторингу ProductsFlow: закрытие P2

- **Дата выполнения:** 2026-11-28
- **Предыдущие этапы:** [baseline до рефакторинга](./highload-review-before-refactoring.md), [отчет P0 + P1](./highload-refactoring-p0-p1-report.md)
- **Область:** 5 микросервисов (**Catalog**, **Identity**, **Order**, **Inventory**, **Support**), **Payment** исключен
- **Статус верификации:** **277 / 277 тестов PASSED**, сборка с `-p:GenerateDocumentationFile=true -warnaserror` без предупреждений и ошибок.

---

## 1. Выполненные задачи P2

### [x] P2.1: Multi-AZ `topologySpreadConstraints` во всех Helm-деплойментах

**Было:** ограничение стояло только в `Support/k8s/deployment-api.yaml`; поды остальных сервисов могли оказаться в одной зоне доступности.

**Сделано:** `maxSkew: 1`, `topologyKey: topology.kubernetes.io/zone`, `whenUnsatisfiable: ScheduleAnyway` добавлены во все **19** Helm-деплойментов:
- **Catalog** (5): api, outbox, owner, readmodel, search workers;
- **Identity** (3): api, keycloak worker, outbox worker;
- **Order** (3): api, outbox worker, saga worker;
- **Inventory** (4): api, outbox, readmodel, saga workers;
- **Support** (4): api, ticket, voice, telegram workers.

`ScheduleAnyway` выбран намеренно: в кластере с одной зоной (dev) поды не зависнут в `Pending`, а в multi-AZ равномерно размазываются по зонам.

### [x] P2.2: Telegram Webhook вместо `replicas: 1` + `Recreate`

**Было:** long-polling `getUpdates` требовал ровно одну реплику со стратегией `Recreate` (иначе Telegram отвечал 409). Это SPOF и простой при каждом деплое.

**Сделано:**
- [SupportTelegramWebhookStore.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Persistence.Postgres/SupportTelegramWebhookStore.cs): долговечная PostgreSQL-очередь `support.telegram_webhook_updates` с дедупликацией по `update_id`, захватом пакета через `FOR UPDATE SKIP LOCKED` (CTE + `UPDATE ... RETURNING`), арендой строк (`lease_id`) и backoff при сбоях. Схема таблицы и частичный индекс `ix_telegram_webhook_updates_due` вынесены в EF Core миграцию [20261129063926_SupportTelegramWebhookUpdates.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Infrastructure/Persistence/Migrations/20261129063926_SupportTelegramWebhookUpdates.cs) (runtime DDL удалён).
- [ReceiveTelegramWebhookEndpoint.cs](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.Api/Endpoints/Telegram/ReceiveTelegramWebhookEndpoint.cs): `POST /api/v1/support/telegram/webhook`. Секрет `X-Telegram-Bot-Api-Secret-Token` сверяется за константное время (`CryptographicOperations.FixedTimeEquals`), размер тела ограничен 64 КБ, `update_id` валидируется, постановка в очередь идемпотентна.
- [SupportTelegramWebhookConsumerService.cs](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.TelegramWorker/SupportTelegramWebhookConsumerService.cs): консьюмер очереди. Реплики не конфликтуют благодаря `SKIP LOCKED`.
- [TelegramWorker/Inject.cs](../../backend/services/Support/src/Hosts/ProductsFlow.Support.Host.TelegramWorker/Inject.cs): параметр `DeliveryMode` (`Webhook` по умолчанию, `Polling` для локальной разработки). В режиме `Webhook` long-polling сервис не запускается.
- Helm: [deployment-telegram-worker.yaml](../../backend/services/Support/helm/support/templates/deployment-telegram-worker.yaml) в режиме `Webhook` работает с `RollingUpdate`, 2+ репликами, [HPA](../../backend/services/Support/helm/support/templates/hpa.yaml) и [PDB](../../backend/services/Support/helm/support/templates/pdb.yaml); в режиме `Polling` сохраняется `replicas: 1` + `Recreate`. Секрет `webhook-secret` прокинут в `support-api` через `Support__TelegramWebhookSecret`. В [values-prod.yaml](../../backend/services/Support/helm/support/values-prod.yaml) прод переведен на `Webhook` с 2 репликами.

> [!IMPORTANT]
> Для включения webhook в проде нужно один раз вызвать Telegram `setWebhook` с публичным HTTPS-адресом `/api/v1/support/telegram/webhook` и `secret_token`, равным значению секрета `webhook-secret`. Ingress уже пропускает путь `/api/v1/support`.

### [x] P2.3: Явные пулы соединений PostgreSQL и MongoDB

- **Support PostgreSQL:** [SupportPostgresOptions](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Persistence.Postgres/Inject.cs) получил `MaxPoolSize=100`, `MinPoolSize=5`, `CommandTimeoutSeconds=30`; значения, явно заданные в строке подключения, не перезаписываются. Те же дефолты применены к `AddSupportStorage` в [SupportInfrastructure.cs](../../backend/services/Support/src/Infrastructure/ProductsFlow.Support.Infrastructure/SupportInfrastructure.cs#L39-L61) (EF Core `DbContext` и `NpgsqlDataSource` API-хоста).
- **Inventory MongoDB:** [InventoryMongoOptions.cs](../../backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.ReadModel.MongoDb/InventoryMongoOptions.cs) получил `MaxConnectionPoolSize=100`, `MinConnectionPoolSize=5`, `ConnectTimeoutSeconds=5`, `SocketTimeoutSeconds=15`, применяются в [MongoInventoryReadModelStore.CreateClientSettings](../../backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.ReadModel.MongoDb/MongoInventoryReadModelStore.cs#L200-L211).

### [x] P2.4: Нагрузочные тесты k6 + SLO-гейт в CI/CD

- Сценарии в [backend/loadtests/k6/](../../backend/loadtests/k6/): `catalog.js`, `identity.js`, `order.js`, `inventory.js`, `support.js` и общая библиотека [lib/common.js](../../backend/loadtests/k6/lib/common.js) с профилями `smoke` / `load` / `stress` и SLO-порогами из `highload_architecture.md` §10 (P99 < 100ms для чтения, поиск < 200ms, checkout > 99.5% успеха, ошибки < 0.5%). Описание в [loadtests/README.md](../../backend/loadtests/README.md).
- В `Jenkinsfile` каждого из 5 сервисов добавлены параметры `RUN_LOAD_TESTS`, `LOAD_BASE_URL`, `LOAD_PROFILE` и стадия **Load Test (k6 SLO gate)** перед Helm Lint: нарушение порога завершает k6 ненулевым кодом и роняет сборку, JSON-сводка архивируется.

> [!NOTE]
> Стадия по умолчанию выключена: нужен `k6` на агенте, стенд `LOAD_BASE_URL` и Jenkins-credential `productsflow-loadtest-token` (JWT). Сами сценарии я не запускал против живого стенда, их корректность проверена только структурно.

---

## 2. Тесты P2

| Проверка | Файл |
| :--- | :--- |
| Пул и таймаут PostgreSQL, уважение явных значений строки подключения | [SupportHighloadP2Tests.cs](../../backend/services/Support/tests/ProductsFlow.Support.Infrastructure.Tests/SupportHighloadP2Tests.cs) |
| Webhook-консьюмер: успех помечается выполненным, сбой откладывается с backoff | там же |
| EF-модель и миграция `support.telegram_webhook_updates` без pending-расхождений и без runtime DDL | там же |
| Режимы доставки `Webhook` / `Polling` | там же |
| Все 19 Helm-деплойментов содержат zone `topologySpreadConstraints`, во всех Jenkinsfile есть k6-гейт и сценарий | там же |
| Пул и таймауты MongoDB | [InventoryStep4InfrastructureTests.cs](../../backend/services/Inventory/tests/ProductsFlow.Inventory.Infrastructure.Tests/InventoryStep4InfrastructureTests.cs) |
| Обновлен счетчик REPR-эндпоинтов Support (16 -> 17) | [SupportArchitectureTests.cs](../../backend/services/Support/tests/ProductsFlow.Support.Infrastructure.Tests/SupportArchitectureTests.cs) |

| Тестовый проект | Результат |
| :--- | :---: |
| `Catalog.Infrastructure.Tests` | 101 / 101 |
| `Identity.Application.Tests` | 3 / 3 |
| `Identity.Infrastructure.Tests` | 18 / 18 |
| `Order.Application.Tests` | 11 / 11 |
| `Order.Infrastructure.Tests` | 79 / 79 |
| `Inventory.Infrastructure.Tests` | 24 / 24 |
| `Support.Infrastructure.Tests` | 26 / 26 |
| `Support.Domain.Tests` | 11 / 11 |
| `Support.Application.Tests` | 4 / 4 |
| `Infrastructure.IntegrationTests` (сборка) | 0 предупреждений, 0 ошибок |

---

## 3. Чек-лист плана исправлений: итог

- [x] **P0.1-P0.4** (Helm `Inventory`/`Support`, реальные воркеры `Support`, checkout `Order` вне транзакции БД, WebSocket-шторм) - см. [отчет P0 + P1](./highload-refactoring-p0-p1-report.md)
- [x] **P1.1-P1.6** (Circuit Breaker + Retry, Rate Limiting + Brotli/Gzip, кэш `/users/me`, N+1 и батчинг, hot-reload Keycloak, JSON-логи) - там же
- [x] **P2.1** `topologySpreadConstraints` во всех Helm-деплойментах
- [x] **P2.2** Telegram Webhook, горизонтальное масштабирование
- [x] **P2.3** Явные пулы PostgreSQL (`Support`) и MongoDB (`Inventory`)
- [x] **P2.4** k6-сценарии и SLO-гейт в `Jenkinsfile`

## 4. Что осталось за рамками и требует действий вне репозитория

1. **Helm не проверялся:** CLI `helm` в окружении отсутствует, поэтому `helm lint` / `helm template` по новым и измененным шаблонам не запускались. Тесты проверяют только наличие и ключевые строки. Стадия `Helm Lint & Template Check` в Jenkins проверит их на агенте.
2. **Webhook в проде:** нужен `setWebhook` в Telegram и секрет `webhook-secret` в Kubernetes.
3. **k6 против живого стенда:** запуск и калибровка порогов под реальную нагрузку.
