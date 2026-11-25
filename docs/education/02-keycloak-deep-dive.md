# Keycloak в платформе ProductsFlow (Deep Dive)

> Отдельный подробный разбор того, как **Keycloak 26.8.2** встроен в ProductsFlow: границы ответственности, конфигурация `productsflow-realm.json`, Standard Token Exchange V2, двухфазная деактивация и отзыв online/offline-сессий, согласованная реактивация, provisioning и reconciliation.

---

## 1. Граница ответственности: Keycloak vs Identity vs доменные сервисы

В ProductsFlow Keycloak используется строго как **стандарт OIDC / Identity Provider**, а **не** как база доменных прав:

```mermaid
flowchart TB
    subgraph KC["Keycloak (OIDC IdP)"]
        K1["Вход, сессии (online/offline), MFA"]
        K2["Выпуск RS256 JWT (TTL 180s), PKCE S256"]
        K3["Ротация ключей JWKS + Discovery"]
        K4["Standard Token Exchange V2"]
        K5["Service Accounts (identity-revocation)"]
    end

    subgraph ID["Прикладной Identity (PostgreSQL + Worker)"]
        I1["Доменные UUID, роли, is_active, аудит"]
        I2["Таблица identity_keycloak_links (user_id ↔ issuer, sub)"]
        I3["Оркестрация деактивации, реактивации и сверки"]
        I4["Публикация событий в RabbitMQ (Leased Outbox)"]
    end

    subgraph SVC["Доменные сервисы (Catalog, Support, Order)"]
        S1["Локальная валидация JWT по кэшу JWKS"]
        S2["Tenant-изоляция и ресурсная авторизация"]
        S3["Транзакционный барьер записи (owner_read_model)"]
        S4["Редкий Token Exchange → Identity /me"]
    end

    KC -- "OIDC Discovery / JWKS" --> SVC
    KC -- "OIDC Discovery / JWKS" --> ID
    ID -- "Admin REST API (kc-admin-api)<br/>только из Identity Worker!" --> KC
    ID -- "RabbitMQ (Outbox / Barrier Proof)" --> SVC
    SVC -- "Token Exchange → GET /me" --> ID
```

**Ключевые архитектурные принципы:**
- Keycloak AuthZ Services (UMA) и сетевой introspection на каждом запросе **не используются**.
- Секрет административного клиента `identity-revocation` хранится **только в `Identity.Host.Worker`** — веб-хосты (`Identity.Host.Api`, `Catalog`, `Support`, `Order`) не имеют прав писать в Keycloak.
- Email и роли Keycloak **не используются** для поиска пользователя или проверки прав администратора. Связь строится строго по защищённому UUID `pf_user_id` и таблице `identity_keycloak_links(user_id, issuer, subject)`.

---

## 2. Разбор `productsflow-realm.json` (10 клиентов и 7 scopes)

Файл: `backend/services/Identity/keycloak/productsflow-realm.json`.

### Глобальные настройки realm
- `sslRequired: "all"` — только HTTPS в production.
- `registrationAllowed: false` — саморегистрация отключена; создание привязок только через доверенный provisioning.
- `accessTokenLifespan: 180` — короткий срок жизни access token (3 минуты).
- `defaultSignatureAlgorithm: "RS256"`.
- `revokeRefreshToken: true`, `refreshTokenMaxReuse: 0` — одноразовая ротация refresh tokens.
- `declarative-user-profile` — атрибут `pf_user_id` имеет `permissions: { view: ["admin"], edit: ["admin"] }` и regex-валидацию UUID. Обычный пользователь не может ни прочитать, ни подменить его через Account Console или регистрацию.

### Client Scopes и Protocol Mappers

| Scope | Mapper | Что добавляет в Access Token |
| --- | --- | --- |
| `productsflow-subject` | `oidc-sub-mapper` + `oidc-usermodel-attribute-mapper` | `sub` и `pf_user_id` (только в access token, `multivalued=false`) |
| `catalog-access` | `oidc-audience-mapper` | `aud: "catalog-api"` |
| `support-access` | `oidc-audience-mapper` | `aud: "support-api"` |
| `order-access` | `oidc-audience-mapper` | `aud: "order-api"` |
| `identity-admin` | `oidc-audience-mapper` | `aud: "identity-api"` |
| `identity-profile` | `oidc-audience-mapper` | `aud: "identity-profile"` |
| `kc-admin-api` | `oidc-admin-api-audience-mapper` | Аудитория URL Admin REST данного realm (обязательно в Keycloak 26.8!) |

### Матрица всех 10 клиентов

| Клиент | Тип | Flow / Назначение | `defaultClientScopes` | `optionalClientScopes` |
| --- | --- | --- | --- | --- |
| `catalog-web` | Public | Auth Code + PKCE S256 | `productsflow-subject`, `catalog-access` | `[]` |
| `support-web` | Public | Auth Code + PKCE S256 | `productsflow-subject`, `support-access` | `[]` |
| `order-web` | Public | Auth Code + PKCE S256 | `productsflow-subject`, `order-access` | `[]` |
| `identity-admin-web` | Public | Auth Code + PKCE S256 | `productsflow-subject`, `identity-admin` | `[]` |
| `catalog-api` | Confidential | Resource Server + **Token Exchange V2** | `productsflow-subject` | `["identity-profile"]` |
| `support-api` | Confidential | Resource Server + **Token Exchange V2** | `productsflow-subject` | `["identity-profile"]` |
| `order-api` | Bearer-only | Resource Server | `productsflow-subject` | `[]` |
| `identity-api` | Bearer-only | Admin HTTP API Identity | `productsflow-subject` | `[]` |
| `identity-profile` | Bearer-only | Целевой ресурс `/api/v1/users/me` | `productsflow-subject` | `[]` |
| `identity-revocation` | Confidential (Service Account) | Admin REST API для `Identity.Host.Worker` | `[]` | `["kc-admin-api"]` |

**Важная особенность Keycloak 26.8.2 (`AdminRoot.java`):**
Для вызовов `/admin/realms/{realm}/...` недостаточно просто выдать сервисному аккаунту роль `realm-management/manage-users`. В Keycloak 26.8 Admin REST требует, чтобы в токене присутствовала аудитория Admin API — её добавляет scope `kc-admin-api` с маппером `oidc-admin-api-audience-mapper`, а клиент `identity-revocation` включает `oidc-usermodel-client-role-mapper` для `resource_access.realm-management.roles`.

---

## 3. Standard Token Exchange V2 (`catalog-api` / `support-api` → `identity-profile`)

Зачем нужен Token Exchange вместо пересылки входящего токена:
- Если `Catalog` перешлёт исходный JWT пользователя в `Identity`, то для работы `/me` пришлось бы либо принимать `aud=catalog-api` в `Identity` (нарушая изоляцию аудиторий), либо выдавать браузеру общий токен на несколько API (риск Confused Deputy).
- С Standard Token Exchange V2 (`RFC 8693`):
  1. `Catalog` (`KeycloakIdentityTokenExchange`) или `Support` (`SupportKeycloakTokenExchange`) отправляет `POST /protocol/openid-connect/token`:
     - `grant_type=urn:ietf:params:oauth:grant-type:token-exchange`
     - `client_id=catalog-api` (или `support-api`) + `client_secret`
     - `subject_token=<входящий JWT пользователя>`
     - `audience=identity-profile`, `scope=identity-profile`
  2. Keycloak проверяет, что клиент конфиденциальный, у него включён `standard.token.exchange.enabled=true` (`enableRefreshRequestedTokenType=no`), субъект активен, а `identity-profile` есть в `optionalClientScopes`.
  3. Keycloak выдаёт новый короткоживущий JWT: `aud="identity-profile"`, `azp="catalog-api"` (или `"support-api"`), `pf_user_id=<UUID>`.
  4. `Identity.Host.Api` на `GET /api/v1/users/me` проверяет `aud="identity-profile"` **и** вхождение `azp` в белый список (`catalog-api`, `support-api`). Попытка вызвать `/me` с `azp=order-api` или `azp=catalog-web` получает `401`.

---

## 4. Двухфазная деактивация и автоматический отзыв сессий (Шаг 5)

Реализация: `IdentityDeactivationService`, `CatalogBarrierConfirmationHandler`, `KeycloakRevocationJobs`, `KeycloakAccountRevoker`, `IdentityDeactivationCompletion`.

### Почему две независимые ветви вместо синхронного вызова из HTTP `PATCH`

Синхронный вызов Keycloak внутри HTTP `PATCH /deactivate` удерживал бы блокировки PostgreSQL и падал при задержках IdP. Поэтому `PATCH /api/v1/users/{userId}/deactivate` **всегда** атомарно сохраняет:
- `users.is_active = false`, `pending_deactivation_id = opId`
- строку в `identity_deactivation_operations`
- запись аудита `deactivation_requested`
- событие `user.deactivation_requested.v1` в `outbox_messages`
и возвращает `202 Accepted` с `Location: /api/v1/users/{userId}/deactivation-operations/{opId}`.

Далее **две независимые ветви** подтверждают деактивацию в любом порядке:

```mermaid
sequenceDiagram
    autonumber
    participant Admin
    participant IdAPI as Identity API
    participant IdDB as Identity PostgreSQL
    participant IdW as Identity Worker
    participant Cat as Catalog Owner/Outbox Workers
    participant KC as Keycloak 26.8.2 Admin REST

    Admin->>IdAPI: PATCH /api/v1/users/{id}/deactivate (aud=identity-api)
    IdAPI->>IdDB: TX: is_active=false, pending_deactivation_id=opId,<br/>insert operation + outbox(user.deactivation_requested.v1)
    IdAPI-->>Admin: 202 Accepted + Location (status: pending)

    par Ветвь 1: Барьер записи Catalog
        IdW->>Cat: RabbitMQ direct queue (user.deactivation_requested.v1)
        Cat->>Cat: TX: Inbox + owner_read_model(is_active=false)<br/>+ Outbox(catalog.owner_write_barrier_committed.v1 + HMAC)
        Cat->>IdW: RabbitMQ confirmation queue
        IdW->>IdDB: TX: Проверка HMAC + catalog_committed_at = now()
    and Ветвь 2: Отзыв в Keycloak
        IdW->>IdDB: Claim (FOR UPDATE SKIP LOCKED + keycloak_lease_id)<br/>Соединение возвращается в пул ДО сети!
        IdW->>KC: 1. client_credentials (scope=kc-admin-api)
        IdW->>KC: 2. GET /admin/realms/{r}/users/{sub} → сверка pf_user_id!
        IdW->>KC: 3. PUT {enabled: false} (до logout!)
        IdW->>KC: 4. POST /logout (online-сессии)
        IdW->>KC: 5. GET /consents → stream GET /offline-sessions/{client} → DELETE ?isOffline=true
        IdW->>IdDB: TX: Проверка lease_id + keycloak_revoked_at = now()
    end

    Note over IdW,IdDB: Последняя из двух ветвей в той же TX:<br/>completed_at = greatest(...), pending_deactivation_id = NULL,<br/>audit(deactivated) + outbox(user.deactivated.v1)
```

### Критичные инженерные детали отзыва в `KeycloakAccountRevoker`
1. **Сверка `pf_user_id` перед любым `PUT`/`POST`/`DELETE`:** если в Keycloak нет такого `subject` (404) или `attributes.pf_user_id` не совпадает с доменным `userId` → возвращается `BindingMismatch` без единого изменения чужого профиля.
2. **Порядок `enabled=false` → `/logout` → offline-сессии:** сначала закрывается вход, чтобы между logout и disable нельзя было создать новую сессию. Если второй шаг упал, повтор видит `enabled == false`, пропускает лишний `PUT` и продолжает отзыв сессий.
3. **Потоковое чтение offline-сессий:** у пользователя могут быть сотни offline-сессий, превышающие `MaxResponseContentBufferSize = 128 KB`. Поэтому запрос идёт с `HttpCompletionOption.ResponseHeadersRead` и парсится через `JsonSerializer.DeserializeAsyncEnumerable<JsonElement>`. Идентификаторы offline-сессий в Keycloak 26.8 могут быть не-UUID строками (`[A-Za-z0-9-_]{1,256}`), поэтому валидируются символьно.
4. **Истёкшая аренда (`keycloak_lease_id`):** время аренды `1 мин`, сетевой бюджет попытки `25с`. Если worker завис и другой worker перехватил и завершил операцию, запоздалый коммит старого worker не пройдёт `WHERE keycloak_lease_id = @lease` и ничего не перезапишет.
5. **Fail-closed при отсутствии конфигурации (`UnconfiguredRevoker`):** если у Worker не задан HTTPS `Keycloak:Authority` или секрет, он всё равно запускается (обслуживая outbox и барьер Catalog), а ветвь Keycloak безопасно возвращает `access_denied` без сетевых вызовов.

---

## 5. Согласованная реактивация и защита от гонки с отзывом (Шаг 6)

Реализация: `IdentityReactivationService`, `IdentityReactivationOperations`, `KeycloakReactivationJobs`, `IdentityReactivationCompletion`.

### Почему сначала Keycloak (`enabled=true`), а потом Identity (`is_active=true`)?
- Если сначала включить `is_active=true` в Identity, а Keycloak окажется недоступен, пользователь будет считаться активным в домене, но не сможет войти.
- В выбранном порядке (`Keycloak → Identity`):
  1. `PATCH /api/v1/users/{userId}/activate` ставит `pending_reactivation_id`, **оставляя `is_active = false`** → `202 Accepted`.
  2. Пока реактивация в ожидании, `Deactivate()` и `Delete()` отклоняются с `409 reactivation_pending` (взаимное исключение в домене + DB check constraint `ck_users_pending_reactivation`).
  3. **30-секундное защитное окно (Grace Window):** если предыдущая деактивация проходила с ретраями (`keycloak_attempts > 1`), `keycloak_next_attempt_at` сдвигается на `keycloak_revoked_at + 30s` (> 25-секундного сетевого бюджета отзыва), чтобы исключить гонку с запоздалым `PUT enabled=false`.
  4. Worker проверяет `pf_user_id` и идемпотентно отправляет `PUT enabled=true` (пропуская `PUT`, если профиль уже включён).
  5. Только после подтверждения Keycloak одна транзакция Identity выставляет `keycloak_enabled_at`, `completed_at`, `is_active = true`, `pending_reactivation_id = NULL` и пишет `user.activated.v1` в outbox для Catalog.
  6. В кратком окне между `PUT enabled=true` и коммитом `user.activated.v1` барьер Catalog остаётся закрытым (**fail-closed**).

---

## 6. Provisioning привязок, дрейф и исторический Reconciliation (Шаг 7)

Реализация: `IdentityKeycloakLinkService`, `IdentityKeycloakReconciliationService`, `KeycloakReconciliationJobs`.

```mermaid
stateDiagram-v2
    [*] --> Provisioned: PUT /keycloak-link (только доверенный Authority)
    Provisioned --> PendingOpWoken: Есть pending deact/react с binding_missing
    Provisioned --> Reconciling: Авто-постановка сверки (unique partial index)

    Reconciling --> BindingMismatch: 404 или pf_user_id != userId (без записи в KC)
    BindingMismatch --> Reconciling: Backoff retry

    Reconciling --> Revoked: Identity inactive/deleted → RevokeAsync()
    Reconciling --> InSync: Identity active + KC enabled=true → verified_at
    Reconciling --> DisabledDrift: Identity active + KC enabled=false<br/>НЕ авто-включаем! Аудит kill-switch
    Reconciling --> Deferred: Доменный статус изменился во время HTTP I/O
    Deferred --> Reconciling: Повторная проверка через 5с
```

### Главные правила безопасности Reconciliation
- **API без секрета Admin REST:** `PUT /api/v1/users/{id}/keycloak-link` и `POST .../reconciliations` только пишут в PostgreSQL; в Keycloak ходит исключительно `Identity.Host.Worker`.
- **Неизменность и уникальность:** повторный `PUT` с теми же `(issuer, subject)` идемпотентен (`200 OK`), попытка привязать другой `subject` к пользователю или занять чужой `(issuer, subject)` даёт `409 Conflict`.
- **Политика дрейфа (`keycloak_disabled_drift`):** если пользователь активен в Identity, но вручную отключён в Keycloak (аварийный kill-switch), сверка **никогда** не включает его обратно автоматически — она фиксирует `outcome = keycloak_disabled_drift`, `verified_at` и запись аудита для явного решения администратора.
- **Пакетный reconciliation исторических деактиваций (`POST /api/v1/keycloak/reconciliations/historical-deactivations`):** отбирает связанных неактивных и удалённых пользователей, у которых не было `keycloak_revoked_at` или сверки `revoked` после последней реактивации (например, деактивированных до миграции `006`), и отзывает их доступ в Keycloak.
- **Приоритет очередей в `KeycloakRevocationWorker`:** `revocations → reactivations → reconciliations` (срочные отзывы никогда не стоят за фоновой сверкой).

---

## 7. Вопросы для самопроверки по Keycloak

1. Зачем в `productsflow-realm.json` нужен отдельный scope `kc-admin-api` с `oidc-admin-api-audience-mapper`?
2. Почему при деактивации сначала выполняется `PUT {enabled: false}`, а только потом `POST /logout` и удаление offline-сессий?
3. Как обрабатывается случай, когда у пользователя сотни offline-сессий, а у `HttpClient` установлен `MaxResponseContentBufferSize = 128 KB`?
4. Почему при согласованной реактивации сначала включается профиль в Keycloak, а только потом `is_active = true` в Identity, а не наоборот?
5. Зачем нужно 30-секундное защитное окно (grace window) при реактивации после деактивации с `keycloak_attempts > 1`?
6. Почему сверка (`KeycloakReconciliationJobs`) для активного пользователя с `enabled=false` в Keycloak возвращает `keycloak_disabled_drift`, а не вызывает `EnableAsync`?
7. Зачем `Identity.Host.Api` не получает секрет `identity-revocation` даже при наличии endpoint `PUT /keycloak-link`?
8. Как защищена сверка от TOCTOU (если пока Worker читал профиль в Keycloak, администратор успел запустить деактивацию)?
