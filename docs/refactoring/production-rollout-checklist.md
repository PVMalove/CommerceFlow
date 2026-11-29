# Production Rollout Runbook — ProductsFlow (.NET Highload P0–P4)

Сводный чек-лист всех инфраструктурных, секретных и проверочных шагов вне репозитория, необходимых для безопасного выката 5 мигрированных микросервисов (**Catalog**, **Identity**, **Order**, **Inventory**, **Support**) в Kubernetes / ArgoCD / Jenkins.

---

## 1. CI/CD и проверка Helm-чартов (Jenkins)

- [ ] **Прогон `Helm Lint & Template Check`:** убедиться, что на Jenkins-агенте установлен CLI `helm`, и пайплайн каждого из 5 сервисов проходит `helm lint` и `helm template` для всех шаблонов (`deployment-*` с `topologySpreadConstraints`, `prometheusrule.yaml`, `hpa.yaml`, `pdb.yaml`, `networkpolicy.yaml`, `job-migrator.yaml`).
- [ ] **Нагрузочный SLO-гейт `k6`:**
  - Установить `k6` на Jenkins-агенте (или использовать Docker-образ `grafana/k6`).
  - Создать Jenkins secret text credential `productsflow-loadtest-token` (JWT тестового пользователя).
  - Прогнать `RUN_LOAD_TESTS=true`, `LOAD_PROFILE=smoke` (затем `load`) против staging-стенда `LOAD_BASE_URL` и откалибровать пороги в `backend/loadtests/k6/lib/common.js`.

---

## 2. Базы данных, миграции и Read-Replicas

- [ ] **PreSync миграции:** проверить, что ArgoCD выполняет PreSync Job `*-migrator --migrate` перед обновлением подов API и воркеров.
  - В `Support` новая EF Core миграция `20261129063926_SupportTelegramWebhookUpdates` создаёт таблицу `support.telegram_webhook_updates` и частичный индекс `ix_telegram_webhook_updates_due` (runtime DDL полностью удалён).
- [ ] **Подключение PostgreSQL Read-Replicas (опционально, при росте read-трафика):**
  - Добавить ключ `read-only-connection-string` в runtime-секреты БД (`identity-db-secret`, `order-db-runtime-secret`, `support-db-runtime-secret`).
  - Указать `secrets.dbReadOnlyConnectionStringKey: read-only-connection-string` в `values-prod.yaml` для `Identity`, `Order` и `Support`.
  - Без этого ключа сервисы безопасно работают на primary без ошибок старта.
- [ ] **Тюнинг Retention/Pruning очередей:** при необходимости переопределить секцию `OutboxRetention` (`Enabled`, `RetentionDays=7`, `BatchSize=1000`, `MaxBatchesPerRun=10`, `IntervalMinutes=15`) в воркерах `Catalog`, `Identity`, `Order`, `Inventory`, `Support`.

---

## 3. Сетевой периметр, Ingress и Rate Limiting

- [ ] **Топология прокси (`ForwardedHeaders`):**
  - По умолчанию `WebHardening:EnableForwardedHeaders=true`, `WebHardening:ForwardLimit=1`, `WebHardening:KnownProxyNetworks` = RFC 1918 + loopback.
  - Если перед NGINX Ingress стоит дополнительный внешний L7 балансировщик / CDN (Cloudflare, ALB и т. д.), увеличить `WebHardening__ForwardLimit` до числа доверенных прокси-прыжков (например, `2`) и добавить их CIDR в `WebHardening__KnownProxyNetworks`.
- [ ] **Дифференцированные лимиты Rate Limiting:** проверить дефолты на под и при необходимости настроить под целевой RPS через env `WebHardening__*`:
  - `PermitLimitPerMinute=600` (глобальный);
  - `StrictWritePermitLimitPerMinute=60` (`checkout`, `deactivate`);
  - `SearchPermitLimitPerMinute=120` (`/api/v1/products/search`);
  - `UploadPermitLimitPerMinute=30` (изображения товаров, голосовые обращения);
  - `WebhookPermitLimitPerMinute=300` (`/api/v1/support/telegram/webhook`).

---

## 4. Support Telegram Webhook (прод)

- [ ] В Kubernetes-секрете `support-telegram-secret` создать ключ `webhook-secret` (случайная криптостойкая строка `[A-Za-z0-9_-]{32,256}`).
- [ ] Убедиться, что в `Support/helm/support/values-prod.yaml` задан `telegramWorker.deliveryMode: Webhook` и `replicas: 2`.
- [ ] Однократно зарегистрировать webhook в Telegram Bot API:
  ```bash
  curl -X POST "https://api.telegram.org/bot${TELEGRAM_BOT_TOKEN}/setWebhook" \
    -H "Content-Type: application/json" \
    -d '{
      "url": "https://<public-domain>/api/v1/support/telegram/webhook",
      "secret_token": "<value-of-webhook-secret>",
      "drop_pending_updates": false
    }'
  ```
- [ ] Проверить `getWebhookInfo`: `last_error_message` пуст, `pending_update_count` не растёт.

---

## 5. Observability: Prometheus Operator и Grafana

- [ ] В `values-prod.yaml` всех 5 сервисов (при наличии `kube-prometheus-stack` / CRD `monitoring.coreos.com/v1`) включить:
  ```yaml
  observability:
    prometheusRule:
      enabled: true
      labels:
        release: kube-prometheus-stack
  ```
- [ ] Импортировать дашборд `backend/observability/grafana/productsflow-highload-slo-dashboard.json` в Grafana.
- [ ] Проверить поступление метрик:
  - `http_server_request_duration_seconds_*` (RED + SLO);
  - `http_resilience_circuit_breaker_transitions_total` и `http_resilience_circuit_breaker_rejected_total`;
  - `outbox_retention_pruned_rows_total`;
  - `dotnet_gc_*`, `dotnet_thread_pool_*` (USE).
- [ ] Убедиться, что `/metrics` и `/health/*` **не доступны** снаружи через публичный Ingress (открыты только внутри кластера).

---

## 6. Storefront (`storefront-api`), внутренний gRPC (`:8081`) и Keycloak Token Exchange V2

- [ ] **Keycloak Realm:** импортировать обновлённый `backend/services/Identity/keycloak/productsflow-realm.json` (scopes `bff-access`, `checkout-quote`; клиенты `productsflow-web`, `productsflow-ios`, `productsflow-bff`, `catalog-checkout`; обновлённый `order-api` с Standard Token Exchange V2).
- [ ] **Kubernetes Secrets для Storefront:**
  - `storefront-keycloak-secret`: ключи `web-client-secret` и `bff-client-secret`.
  - `storefront-redis-secret`: ключ `connection-string` (Redis для зашифрованных Web-сессий и fail-open публичного кэша).
  - `storefront-session-cipher-secret`: ключ `encryption-key` (32-байтный Base64 ключ AES-256-GCM; при ротации прежний ключ переносится в `BffRedis__PreviousSessionEncryptionKeys__v1`).
  - `storefront-tls`: TLS-сертификат Ingress для `/api/web/v1` и `/api/ios/v1`.
- [ ] **Внутренние gRPC-порты (`8081`, `kubernetes.io/h2c`):** проверить, что Helm-чарты `Catalog`, `Identity` и `Order` раскатаны с портом `grpc: 8081` в `Service` и `NetworkPolicy` (доступ только для подов `app.kubernetes.io/part-of: productsflow`, без экспонирования в публичный Ingress).
- [ ] **Order БД и компактизация `idempotency_keys`:**
  - Прогнать `Order.Host.Migrator` для применения `002_bff_checkout_and_cart_version.sql` (`carts.cart_version` и метаданные `idempotency_keys`).
  - Проверить в `Order.Host.OutboxWorker` метрику `outbox_retention_pruned_rows_total{target="order.idempotency_keys"}` (7-дневная компактизация `request_fingerprint_v2` + 90-дневное удаление архивных строк).
- [ ] **Order → Catalog Token Exchange V2 (опционально для строгой изоляции аудиторий):**
  - Задать в `Order` `OrderCatalogClient__TokenExchange__Enabled=true` и смонтировать `OrderCatalogClient__TokenExchange__ClientSecret` клиента `order-api`.
- [ ] **Helm & k6 для Storefront:** прогнать `helm lint`/`helm template` для `backend/services/Storefront/helm/storefront` и нагрузочный SLO-гейт `k6 run backend/loadtests/k6/storefront.js`.

