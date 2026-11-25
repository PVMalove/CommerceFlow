# Identity

C#-реализация хранит учётные записи, аудит и исходящие события в PostgreSQL. Рабочий процесс `ProductsFlow.Identity.Host.Worker` публикует outbox и завершает деактивацию после подтверждения барьера Catalog и отзыва сессий Keycloak. В Python deactivation endpoint возвращал завершённое состояние сразу после локального коммита. В C# операция имеет отдельную фазу ожидания.

## Контракт деактивации

1. `IdentityDeactivationService.RequestAsync` принимает идентификатор проверенного субъекта. Сервис проверяет активного администратора в PostgreSQL и сохраняет `is_active = false`, `pending_deactivation_id`, запись аудита и `user.deactivation_requested.v1` одной транзакцией. Повтор запроса во время ожидания возвращает тот же идентификатор. Активация и удаление ждут завершения операции. HTTP endpoint возвращает `202 Accepted` и указывает статус операции в `Location`.
2. Identity направляет запрос прямо в durable-очередь владельцев Catalog. Catalog атомарно сохраняет inbox, неактивный статус в `owner_read_model` и подписанное `catalog.owner_write_barrier_committed.v1` в outbox. После коммита на этой write-БД ожидающие записи владельца отклоняются. Версия берётся из монотонного ID outbox Identity.
3. Publisher Catalog направляет подтверждение в `identity.catalog-barrier-events`. Identity проверяет HMAC и текущий `pending_deactivation_id`, затем сохраняет `catalog_committed_at`.
4. Независимый worker Identity берёт доверенную пару `(issuer, subject)` из `identity_keycloak_links` и проверяет, что защищённый `pf_user_id` в Keycloak соответствует профилю. Через Admin REST он отключает профиль, снимает online-сессии и удаляет найденные offline-сессии. После успешного отзыва сохраняется `keycloak_revoked_at`.
5. Последнее из двух подтверждений завершает операцию, сохраняет финальное `user.deactivated.v1` и аудит одной транзакцией. Повтор доставки и запоздалый результат истёкшей аренды не меняют сохранённый результат.

Таймаут, перезапуск и попадание в DLQ оставляют статус ожидания. Сбой Keycloak не задерживает применение барьера Catalog. Частично выполненный отзыв повторяется после экспоненциальной задержки. Worker пропускает повторное отключение уже выключенного профиля и продолжает отзыв сессий. После устранения причины доставку повторяют с исходным ID и телом. Для каталога с несколькими независимыми write-партициями понадобится подтверждение каждой затронутой партиции.

## Запуск

- Применить SQL-миграции Identity по порядку. Для существующей базы с исходной схемой начать с `002_catalog_deactivation_barrier.sql`. Миграции `003` и `004` создают индексы через `CREATE INDEX CONCURRENTLY` и выполняются отдельно в autocommit.
- Настроить `ConnectionStrings__Identity`, `RabbitMq__Address`, `RabbitMq__Username`, `RabbitMq__Password`, `RabbitMq__DeactivationProofKey` для нового worker. `RabbitMq__CatalogOwnerQueue` должен совпадать с `RabbitMq__QueueName` Catalog Owner Worker. По умолчанию используется `catalog.user-events`.
- Выделенный 32-байтный ключ в Base64 передаётся только Identity Worker и Catalog Owner Worker. Helm Catalog читает ключ `deactivation-proof-key` из существующего Secret, указанного в `secrets.deactivationProofSecretName`. При ротации сначала освободить очереди подтверждений и завершить операции в ожидании, поскольку текущий протокол проверяет один ключ.
- Перед включением двухфазного завершения остановить старые worker Identity и применить `005`–`007`. Миграция `007` выполняется в autocommit. Для согласованной реактивации применить `008` и отдельно в autocommit `009`. Для provisioning привязок и сверки исторических деактиваций применить `010`, затем отдельно в autocommit `011` и `012`. Заполнить `identity_keycloak_links` через `PUT /api/v1/users/{userId}/keycloak-link` и выдать worker `Keycloak__Authority`, `Keycloak__RevocationClientId` и `Keycloak__RevocationClientSecret`. Операции, завершённые до миграции `006`, сверяются пакетным вызовом `POST /api/v1/keycloak/reconciliations/historical-deactivations`.
- Для production выделить учётные записи RabbitMQ на сервис и применить AMQPS, ограничения на отправку пользовательских событий и прямую публикацию в очереди других сервисов. Во время cutover должен действовать один источник монотонных версий Identity.

```bash
dotnet run --project services/Identity/src/ProductsFlow.Identity.Host.Worker -c Release
```

## Подготовка к High-Throughput Enterprise

Worker захватывает ограниченные пакеты из outbox через `FOR UPDATE SKIP LOCKED` и аренду. Соединение PostgreSQL освобождается до публикации по сети. Истёкшая аренда может быть перевыдана, а старый издатель не может перезаписать результат нового. Ревизия записи пользователя защищает ожидающую операцию от сохранения устаревшего состояния.

Для эксплуатационного SLO нужны возраст старейшей незавершённой операции, интервал от коммита запроса до коммита Catalog и интервал до завершения в Identity. `IdentitySloMetricsSampler` асинхронно опрашивает PostgreSQL и публикует `identity.deactivation.pending.count`, `identity.deactivation.oldest_pending.age`, `identity.reactivation.pending.count`, `identity.reactivation.oldest_pending.age`, `identity.reconciliation.pending.count`, `identity.outbox.unpublished.count` и `identity.outbox.oldest_unpublished.age`, а `IdentityLifecycleTelemetry` записывает гистограммы фаз `identity.deactivation.phase.duration` и счётчики/длительности операций Keycloak (`identity.keycloak.operations`, `identity.keycloak.operation.duration`). `ProductsFlow.Identity.Host.Api` отдаёт кластерно-внутренний `/metrics` (Prometheus) и `/health/live`, `/health/ready`, а `ProductsFlow.Identity.Host.Worker` собран на чистом `dotnet/runtime:10.0` без ASP.NET Core с экспортом OTLP gRPC.

## Docker, Kubernetes и Helm

- Multi-stage [Dockerfile](Dockerfile) (контекст сборки `backend/`) собирает два non-root образа (`USER $APP_UID`, `DOTNET_gcServer=1`, `DOTNET_GCDynamicAdaptationMode=1`, `DOTNET_GCHeapHardLimitPercent=0x4B`):
  - `--target api` (`mcr.microsoft.com/dotnet/aspnet:10.0`)
  - `--target worker` (`mcr.microsoft.com/dotnet/runtime:10.0`)
- Helm chart находится в [helm/identity](helm/identity/Chart.yaml) (`values.yaml`, `values-dev.yaml`, `values-prod.yaml`), прямые манифесты — в `k8s/`.
- **Разделение секретов:** `identity-api` получает только `ConnectionStrings__Identity` и `Keycloak__Authority`. Секреты RabbitMQ, `RabbitMq__DeactivationProofKey` и `Keycloak__RevocationClientSecret` монтируются **только** в `identity-worker`. Ingress публикует только `/api/v1/users` и `/api/v1/keycloak` (без `/metrics` и `/health/*`).
- Graceful shutdown: `preStop: sleep 5` + `Observability__ShutdownTimeoutSeconds=20` + буфер `5s` = `terminationGracePeriodSeconds: 30`. [Publisher confirms и consumer ACK](https://www.rabbitmq.com/docs/confirms)


## HTTP API и Keycloak

`ProductsFlow.Identity.Host.Api` принимает access token Keycloak с аудиторией `identity-api` на административных маршрутах. Активность и роль администратора проверяются в PostgreSQL. Требуются подписанный `pf_user_id` и `sub` доверенного realm. Роль, email и имя из JWT не определяют полномочия.

| Запрос | Успешный ответ |
| --- | --- |
| `PATCH /api/v1/users/{userId}/deactivate` | `202 Accepted`, `operation_id`, `status: pending` и `Location`. Повтор в ожидании даёт тот же ID. |
| `GET /api/v1/users/{userId}/deactivation-operations/{operationId}` | `200 OK` с `pending` или `completed`, `requested_at`, `catalog_committed_at`, `keycloak_revoked_at`, `keycloak_failure` и `completed_at`. После повторной активации доменного профиля прежний статус сохраняется. |
| `PATCH /api/v1/users/{userId}/activate` | `202 Accepted`, `operation_id`, `status: pending` и `Location`. Профиль остаётся неактивным до подтверждения `enabled=true` в Keycloak. Повтор в ожидании возвращает тот же ID. |
| `GET /api/v1/users/{userId}/reactivation-operations/{operationId}` | `200 OK` с `pending` или `completed`, `requested_at`, `keycloak_enabled_at`, `keycloak_failure` и `completed_at`. Завершённый статус сохраняется после последующей деактивации. |
| `PUT /api/v1/users/{userId}/keycloak-link` | `201 Created` (или `200 OK` при идемпотентном повторе) с `user_id`, `issuer`, `subject`, `created_at`, `verified_at` и `reconciliation_id`. Пробуждает ожидающие операции с `binding_missing`, иначе ставит автоматическую сверку `pf_user_id`. |
| `GET /api/v1/users/{userId}/keycloak-link` | `200 OK` с сохранённой привязкой и временем подтверждения `verified_at`. |
| `POST /api/v1/users/{userId}/keycloak-reconciliations` | `202 Accepted` и `Location` для одиночной сверки привязки и статуса Keycloak. Идемпотентен во время ожидания. |
| `GET /api/v1/users/{userId}/keycloak-reconciliations/{reconciliationId}` | `200 OK` с `pending`/`completed`, `outcome` (`in_sync`, `revoked`, `keycloak_disabled_drift`), `keycloak_failure`, `requested_at`, `completed_at`. |
| `POST /api/v1/keycloak/reconciliations/historical-deactivations` | `202 Accepted` с `enqueued_count` и `reconciliation_ids` (параметр `limit`, по умолчанию `100`, диапазон `1..500`) для неактивных и удалённых пользователей без подтверждённого отзыва Keycloak. |
| `GET /api/v1/users/me` | Минимальный профиль `id`, `role`, `is_active` для обменянного JWT с аудиторией `identity-profile` и `azp` из белого списка доверенных сервисов (по умолчанию `catalog-api`, `support-api`; переопределяется через `Keycloak__ProfileAuthorizedParties`). |

Запрос без подходящего токена получает `401`. Отсутствие актуальных прав администратора или попытка реактивировать/привязать удалённую учётную запись даёт `403`. Несовпадение пользователя и операции даёт `404`. Недоверенный `issuer` или пустой `subject` возвращает `400`. Конфликт состояния (`already_deactivated`, `already_active`, `deactivation_pending`, `reactivation_pending`, `keycloak_link_conflict`, `keycloak_subject_already_linked`) возвращает `409`.

`catalog_committed_at`, `keycloak_revoked_at` и `keycloak_enabled_at` отмечают время фиксации подтверждений в Identity. Поле `keycloak_failure` содержит один из кодов `binding_missing`, `binding_mismatch`, `access_denied`, `keycloak_unavailable`. Worker очищает код после успешного отзыва, включения или сверки.

Перед запуском API и обновлением worker примените миграции `005`–`012`. Миграция `005` восстанавливает историю из сохранившегося outbox и добавляет текущие ожидающие операции из таблицы пользователей. Для API задайте `ConnectionStrings__Identity` и точный `Keycloak__Authority`, например `https://sso.example.test/realms/productsflow`. Секрет `identity-revocation` передаётся только в Worker; API не вызывает Admin REST напрямую. Схема API ожидает HTTPS для discovery. Для HTTPS между Catalog и Identity настройте сертификат Kestrel или внутренний TLS-прокси.

```bash
dotnet run --project services/Identity/src/ProductsFlow.Identity.Host.Api -c Release
```

Импорт realm и назначение `pf_user_id` описаны в [конфигурации Keycloak](keycloak/README.md). Коммит Catalog прекращает бизнес-записи владельца даже при действительном JWT. Блокировка в Keycloak прекращает новые входы, refresh и token exchange этого пользователя. Ранее выданный JWT локально проверяется до своего срока жизни, а запись в Catalog запрещает его собственный барьер. Согласованная реактивация через `PATCH /api/v1/users/{userId}/activate` сначала подтверждает `enabled=true` в Keycloak (после завершения деактивации и защитного окна при ретраях отзыва), затем одной транзакцией включает доменный профиль и публикует `user.activated.v1` для Catalog. Сверка Keycloak для неактивных/удалённых профилей отзывает доступ в Keycloak (`revoked`), а для активного пользователя с отключённым профилем в Keycloak фиксирует `keycloak_disabled_drift` без автоматического включения (сохраняя аварийную блокировку).

## Проверка отзыва, реактивации и сверки

Интеграционные тесты используют временные контейнеры Keycloak и PostgreSQL. Они проверяют повтор отзыва, блокировку login, online и offline refresh, token exchange, согласованное восстановление доступа через `enabled=true`, grace-window после ретраев отзыва, provisioning и уникальность `identity_keycloak_links`, обнаружение `keycloak_disabled_drift`, пакетную сверку исторических деактиваций, восстановление после сбоя Admin REST и отката финального коммита.

```bash
dotnet test tests/ProductsFlow.Infrastructure.IntegrationTests -c Release --filter 'FullyQualifiedName~IdentityKeycloak'
```
