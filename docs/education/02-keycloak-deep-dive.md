# Keycloak в платформе ProductsFlow (Deep Dive)

> Полный архитектурный и эксплуатационный разбор интеграции **Keycloak 26.8.2** в ProductsFlow: границы ответственности, модель сессий (online/offline) и logout, конфигурация `productsflow-realm.json`, анатомия реальных токенов, **Standard Token Exchange V2**, двухфазная деактивация, согласованная реактивация, provisioning/reconciliation и стратегия **Zero-Downtime Cutover** со старого Identity.

---

## 1. Граница ответственности: Keycloak vs Identity vs доменные сервисы

В ProductsFlow Keycloak используется строго как **стандарт OIDC / Identity Provider**, а **не** как база доменных прав:

```mermaid
flowchart TB
    subgraph KC["Keycloak 26.8.2 (OIDC IdP)"]
        K1["Вход, сессии (online/offline), MFA"]
        K2["Выпуск RS256 JWT (TTL 180s), PKCE S256"]
        K3["Ротация ключей JWKS + OIDC Discovery"]
        K4["Standard Token Exchange V2 (RFC 8693)"]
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
    ID -- "Admin REST API (kc-admin-api)<br/>только из Identity.Host.Worker!" --> KC
    ID -- "RabbitMQ (Outbox / HMAC Barrier Proof)" --> SVC
    SVC -- "Token Exchange → GET /me" --> ID
```

**Ключевые архитектурные принципы:**
- Keycloak AuthZ Services (UMA) и сетевой introspection на каждом запросе **не используются**.
- Секрет административного клиента `identity-revocation` хранится **только в `Identity.Host.Worker`** — веб-хосты (`Identity.Host.Api`, `Catalog`, `Support`, `Order`) не имеют прав писать в Keycloak.
- Email и роли Keycloak **не используются** для поиска пользователя или проверки прав администратора. Связь строится строго по защищённому UUID `pf_user_id` и таблице `identity_keycloak_links(user_id, issuer, subject)`.

---

## 2. Теория сессий Keycloak и механика Logout

Чтобы грамотно отзывать доступ в production, нужно понимать, какие именно сессии живут внутри Keycloak:

| Тип сессии | Где хранится | Чем определяется срок жизни | Отзывается через `POST /logout`? |
| --- | --- | --- | --- |
| **SSO Session (Online)** | Infinispan (память/кластер Keycloak) | `ssoSessionIdleTimeout` и `ssoSessionMaxLifespan` | **Да** |
| **Client Session** | Внутри SSO Session (по одной на каждый клиент: `catalog-web`, `support-web`) | Пока жива родительская SSO Session | **Да** (вместе с SSO Session) |
| **Offline Session** | **Персистентно в БД Keycloak** (выдаётся при scope `offline_access`) | `offlineSessionIdleTimeout` (по умолчанию 30 дней!) — переживает перезапуск Keycloak и выход из браузера! | **НЕТ!** Требует отдельного перебора `GET /consents` → `GET /offline-sessions/{client}` → `DELETE /sessions/{id}?isOffline=true` |

### Три способа завершения сессии (Logout) в OIDC / Keycloak
1. **Front-Channel Logout:** браузер открывает скрытые `<iframe>` ко всем клиентам; ненадёжен (зависит от браузера, third-party cookies, закрытых вкладок).
2. **Back-Channel Logout (`OIDC Back-Channel Logout 1.0`):** Keycloak сам шлёт HTTP POST `logout_token` на зарегистрированный endpoint каждого приложения. Требует, чтобы все сервисы хранили локальный blacklist `sid`.
3. **Admin REST Forced Revocation + Domain Write Barrier (выбран в ProductsFlow):**
   - `Identity.Host.Worker` принудительно отключает аккаунт (`PUT enabled=false`), убивает все online-сессии (`POST /logout`) **и** потоково удаляет все offline-сессии (`DELETE ?isOffline=true`).
   - Параллельно `Catalog` мгновенно закрывает запись через транзакционный барьер `owner_read_model`, не дожидаясь истечения 180-секундного access token.

---

## 3. Разбор `productsflow-realm.json` (10 клиентов и 7 scopes)

Файл: `backend/services/Identity/keycloak/productsflow-realm.json`.

### Глобальные настройки realm
- `sslRequired: "all"` — только HTTPS в production.
- `registrationAllowed: false` — саморегистрация отключена; создание привязок только через доверенный provisioning.
- `accessTokenLifespan: 180` — короткий срок жизни access token (3 минуты).
- `defaultSignatureAlgorithm: "RS256"`.
- `revokeRefreshToken: true`, `refreshTokenMaxReuse: 0` — одноразовая ротация refresh tokens с немедленной детекцией повторного использования.
- `declarative-user-profile` — атрибут `pf_user_id` имеет `permissions: { view: ["admin"], edit: ["admin"] }` и regex-валидацию UUID. Обычный пользователь не может ни прочитать, ни подменить его через Account Console или API профиля.

### Client Scopes и Protocol Mappers

| Scope | Mapper | Что добавляет в Access Token |
| --- | --- | --- |
| `productsflow-subject` | `oidc-sub-mapper` + `oidc-usermodel-attribute-mapper` | `sub` и `pf_user_id` (только в access token, `multivalued=false`) |
| `catalog-access` | `oidc-audience-mapper` | `aud: "catalog-api"` |
| `support-access` | `oidc-audience-mapper` | `aud: "support-api"` |
| `order-access` | `oidc-audience-mapper` | `aud: "order-api"` |
| `identity-admin` | `oidc-audience-mapper` | `aud: "identity-api"` |
| `identity-profile` | `oidc-audience-mapper` | `aud: "identity-profile"` |
| `kc-admin-api` | `oidc-admin-api-audience-mapper` | Аудитория URL Admin REST данного realm (**обязательно в Keycloak 26.8!**) |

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

---

## 4. Аннотированные примеры реальных JWT Keycloak 26.8.2

### A. Пользовательский Access Token для `catalog-api`

```json
{
  "iss": "https://sso.example.test/realms/productsflow",
  "sub": "8f2c1b0a-7d91-4f3b-b3a4-2c1e9d014512",
  "pf_user_id": "0196a3f0-9c2d-7e41-8b10-5f3b98a1c001",
  "aud": "catalog-api",
  "azp": "catalog-web",
  "typ": "Bearer",
  "sid": "3f9a8120-2b4d-4d0e-9e6a-0a1122334455",
  "jti": "onrtac:9c8b7a6f-5432-4100-9876-abcdef012345",
  "iat": 1764072000,
  "nbf": 1764072000,
  "exp": 1764072180
}
```
- **Обратите внимание:** в токене **нет** `realm_access.roles`, `email` или `groups` — минимальный размер, нулевая утечка PII и жёсткое разделение AuthN/AuthZ.
- `aud` — **строго одна строка** (`"catalog-api"`).
- `exp - iat == 180` секунд.

### B. Service Account Token (`identity-revocation`) для Admin REST в Keycloak 26.8.2

```json
{
  "iss": "https://sso.example.test/realms/productsflow",
  "sub": "f001b22c-1122-4334-8556-778899aabbcc",
  "aud": "https://sso.example.test/admin/realms/productsflow",
  "azp": "identity-revocation",
  "typ": "Bearer",
  "resource_access": {
    "realm-management": {
      "roles": ["manage-users", "view-users", "query-users"]
    }
  },
  "iat": 1764072000,
  "exp": 1764072180
}
```
**Почему это критично в Keycloak 26.8.2 (`AdminRoot.java`):**
Начиная с новых веток Keycloak 26.x, Admin REST строго проверяет наличие URL Admin API в `aud`. Без scope `kc-admin-api` (с маппером `oidc-admin-api-audience-mapper`) и клиентского маппера ролей `realm-management` запросы `/admin/realms/{realm}/users/...` получают `401/403` даже при назначенной роли `manage-users`.

---

## 5. Standard Token Exchange V2 (`RFC 8693`)

```mermaid
sequenceDiagram
    autonumber
    participant Web as support-web / catalog-web
    participant Svc as Support API / Catalog API
    participant KC as Keycloak /protocol/openid-connect/token
    participant IdAPI as Identity API (/api/v1/users/me)

    Web->>Svc: Запрос с Bearer JWT(aud=support-api, azp=support-web)
    Note over Svc: Нужно узнать актуальную роль и is_active пользователя
    Svc->>KC: POST grant_type=urn:ietf:params:oauth:grant-type:token-exchange<br/>client_id=support-api, client_secret=...<br/>subject_token=JWT, audience=identity-profile, scope=identity-profile
    KC-->>Svc: Новый JWT(aud=identity-profile, azp=support-api, pf_user_id=UUID)<br/>без refresh_token!
    Svc->>IdAPI: GET /api/v1/users/me (Bearer новый JWT)
    IdAPI->>IdAPI: Проверка aud=="identity-profile" И azp ∈ {catalog-api, support-api}
    IdAPI-->>Svc: 200 OK { id, role, is_active } (Cache-Control: no-store)
```

### Почему Standard Token Exchange V2 лучше Legacy Token Exchange и проброса токена
1. **Проброс исходного токена (Token Passthrough)** ломает принцип единой аудитории: `Identity` пришлось бы принимать `aud=catalog-api` и `aud=support-api`, открывая путь к Confused Deputy.
2. **Legacy Token Exchange V1** в Keycloak был preview-фичей с хрупкими fine-grained permissions; **Standard Token Exchange V2** — стабильный стандарт RFC 8693, опирающийся на `optionalClientScopes` (`identity-profile`) и флаг `standard.token.exchange.enabled=true` с `enableRefreshRequestedTokenType=no` (обменный токен никогда не получает refresh token!).
3. **Двойная защита на `/me`:** `Identity.Host.Api` проверяет не только `aud=identity-profile`, но и `azp` по белому списку (`catalog-api`, `support-api`). Даже если другой клиент получит доступ к scope, без добавления в allowlist `Identity` он получит `401`.

---

## 6. Двухфазная деактивация и автоматический отзыв сессий (Шаг 5)

Реализация: `IdentityDeactivationService`, `CatalogBarrierConfirmationHandler`, `KeycloakRevocationJobs`, `KeycloakAccountRevoker`, `IdentityDeactivationCompletion`.

### Почему две независимые ветви вместо синхронного вызова из HTTP `PATCH`
Синхронный вызов Keycloak внутри HTTP `PATCH /deactivate` удерживал бы блокировки PostgreSQL и падал при задержках IdP. Поэтому `PATCH /api/v1/users/{userId}/deactivate` атомарно сохраняет `users.is_active = false`, `pending_deactivation_id`, строку в `identity_deactivation_operations`, аудит `deactivation_requested` и событие `user.deactivation_requested.v1` в `outbox_messages`, возвращая **`202 Accepted`** с `Location: /api/v1/users/{userId}/deactivation-operations/{opId}`.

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

### Пять критичных инженерных деталей `KeycloakAccountRevoker`
1. **Сверка `pf_user_id` перед любой мутацией:** если `subject` не найден (404) или `attributes.pf_user_id` не равен доменному `userId` → `BindingMismatch`, ни одного `PUT`/`POST`/`DELETE` не отправляется (невозможно случайно заблокировать чужой аккаунт при ошибке provisioning).
2. **Строгий порядок `enabled=false` → `/logout` → offline-сессии:** сначала закрывается возможность логина, чтобы между `/logout` и `enabled=false` нельзя было открыть новую сессию. При ретрае после частичного сбоя `PUT` пропускается, если `enabled` уже `false`.
3. **Потоковое чтение offline-сессий (`IAsyncEnumerable`):** запрос идёт с `HttpCompletionOption.ResponseHeadersRead` и парсится через `JsonSerializer.DeserializeAsyncEnumerable<JsonElement>`, сохраняя память `O(1)` даже при сотнях сессий сверх `MaxResponseContentBufferSize = 128 KB`. ID offline-сессий валидируются по символьному классу `[A-Za-z0-9-_]{1,256}` (в Keycloak 26.8 они не всегда UUID).
4. **Fencing Token (`keycloak_lease_id`):** аренда `60s` > сетевой бюджет `25s`. Запоздалый коммит зависшего воркера не пройдёт `WHERE keycloak_lease_id = @lease`.
5. **Fail-closed (`UnconfiguredRevoker`):** при отсутствии конфигурации Admin REST воркер всё равно запускается (обслуживая outbox и Catalog-барьер), а ветвь Keycloak безопасно возвращает `access_denied`.

---

## 7. Согласованная реактивация (Шаг 6) и Provisioning/Reconciliation (Шаг 7)

### Согласованная реактивация (`Keycloak → Identity`)
1. `PATCH /api/v1/users/{userId}/activate` ставит `pending_reactivation_id`, **оставляя `is_active = false`** → `202 Accepted`.
2. Пока реактивация в ожидании, `Deactivate()` и `Delete()` отклоняются с `409 reactivation_pending` (в домене + DB check constraint `ck_users_pending_reactivation`).
3. **30-секундное защитное окно (Grace Window):** если предыдущая деактивация проходила с ретраями (`keycloak_attempts > 1`), `keycloak_next_attempt_at` сдвигается на `keycloak_revoked_at + 30s` (> 25s сетевого бюджета отзыва), исключая гонку с «прилетевшим с задержкой» `PUT enabled=false`.
4. Worker проверяет `pf_user_id` и идемпотентно вызывает `PUT enabled=true`.
5. Только после успеха Keycloak одна транзакция Identity выставляет `keycloak_enabled_at`, `completed_at`, `is_active = true`, `pending_reactivation_id = NULL` и пишет `user.activated.v1` в outbox. В кратком окне до доставки события барьер Catalog остаётся закрытым (**fail-closed**).

### Конечный автомат Reconciliation (`KeycloakReconciliationJobs`)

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
    Reconciling --> Deferred: Доменный статус изменился во время HTTP I/O (TOCTOU)
    Deferred --> Reconciling: Повторная проверка через 5с
```

### Полная таблица кодов ошибок и действий оператора

| Код ошибки / Исход | Причина | Поведение системы | Действие оператора / Runbook |
| --- | --- | --- | --- |
| `binding_missing` | У пользователя нет строки в `identity_keycloak_links` | Задача ждёт; при вызове `PUT /keycloak-link` **автоматически просыпается** (`keycloak_next_attempt_at = now`) | Выполнить provisioning привязки через Admin API |
| `binding_mismatch` | В Keycloak `404` по `sub` или `pf_user_id != userId` | Запись в Keycloak **заблокирована**; retry с backoff + метрика SLO | Сверить `sub` и атрибут `pf_user_id` в Keycloak Admin |
| `access_denied` | Неверные креды `identity-revocation`, нет scope `kc-admin-api` или активен `UnconfiguredRevoker` | Безопасный fail-closed, retry с backoff | Проверить K8s Secret воркера и роли `realm-management` |
| `keycloak_unavailable` | Сетевой сбой, 5xx или таймаут бюджета `25s` | Retry с экспоненциальным backoff (до 5 мин) | Проверить доступность и здоровье кластера Keycloak |
| `keycloak_disabled_drift` | В Identity `is_active=true`, а в Keycloak `enabled=false` (ручной kill-switch) | **Не включает автоматически!** Завершает сверку с записью аудита | Явно принять решение: либо деактивировать в Identity, либо реактивировать |
| `deferred` | За время HTTP-вызова в Keycloak статус пользователя в Identity успел измениться (TOCTOU) | Повторная сверка через 5с | Автоматически саморазрешается |
| `reactivation_pending` | Попытка деактивировать/удалить пользователя во время незавершённой реактивации | HTTP `409 Conflict` | Дождаться завершения операции реактивации |

---

## 8. Стратегия Zero-Downtime Cutover (переход со старого Identity на Keycloak)

Миграция авторизации на живой системе без простоя (Big Bang недопустим!) выполняется в **4 контролируемых шага**:

1. **Фаза 1 — Dual-Accept (сосуществование):**
   - В `Catalog` и `Support` включается поддержка Keycloak JWKS параллельно с флагом обратной совместимости (`AllowLegacyIdentityTokens = true`).
   - Выкатывается `Identity.Host.Worker` с подключённым `identity-revocation` и метриками SLO (`IdentitySloMetricsSampler`).
2. **Фаза 2 — Provisioning & Historical Reconciliation:**
   - Пользователи мигрируются в Keycloak с заполнением защищённого атрибута `pf_user_id`; в Identity вызывается `PUT /api/v1/users/{id}/keycloak-link`.
   - Запускается `POST /api/v1/keycloak/reconciliations/historical-deactivations`, чтобы все ранее деактивированные/удалённые аккаунты были гарантированно отозваны и в Keycloak.
3. **Фаза 3 — Переключение клиентов (Canary / По сервисам):**
   - Фронтенды (`catalog-web`, `support-web`, `order-web`, `identity-admin-web`) переводятся на OIDC Authorization Code + PKCE в Keycloak.
   - По метрикам Prometheus отслеживается падение трафика legacy-токенов до 0% и отсутствие `binding_mismatch` / `access_denied`.
4. **Фаза 4 — Отключение Legacy:**
   - Выставляется `AllowLegacyIdentityTokens = false`, удаляются старые ключи подписи и legacy-секреты.

---

## 9. Вопросы для самопроверки по Keycloak (15 вопросов)

1. Чем отличается **Online SSO Session** от **Offline Session** в Keycloak, и почему одного вызова `POST /logout` недостаточно для полного отзыва доступа?
2. Зачем в `productsflow-realm.json` нужен отдельный scope `kc-admin-api` с `oidc-admin-api-audience-mapper` и маппер ролей `realm-management`?
3. Почему при деактивации сначала выполняется `PUT {enabled: false}`, а только потом `POST /logout` и удаление offline-сессий?
4. Как `KeycloakAccountRevoker` обрабатывает пользователя с тысячами offline-сессий при жёстком лимите `MaxResponseContentBufferSize = 128 KB`?
5. Почему ID offline-сессий в Keycloak 26.8 нельзя парсить строго через `Guid.TryParse`?
6. Чем Standard Token Exchange V2 (`RFC 8693`) лучше пересылки исходного токена пользователя между микросервисами, и зачем флаг `enableRefreshRequestedTokenType=no`?
7. Почему при согласованной реактивации сначала включается профиль в Keycloak, а только потом `is_active = true` в Identity, а не наоборот?
8. Зачем нужно 30-секундное защитное окно (grace window) при реактивации после деактивации с `keycloak_attempts > 1`?
9. Почему сверка (`KeycloakReconciliationJobs`) для активного пользователя с `enabled=false` в Keycloak возвращает `keycloak_disabled_drift`, а не вызывает `EnableAsync`?
10. Как защищена сверка от TOCTOU (если пока Worker читал профиль в Keycloak, администратор успел запустить деактивацию)?
11. Зачем `Identity.Host.Api` физически не получает секрет `identity-revocation` даже при наличии endpoint `PUT /keycloak-link`?
12. Что происходит с «зависшей» на `binding_missing` операцией деактивации в момент вызова `PUT /api/v1/users/{id}/keycloak-link`?
13. Зачем нужен пакетный endpoint `POST /api/v1/keycloak/reconciliations/historical-deactivations` при миграции со старого Identity?
14. Как `KeycloakRevocationWorker` гарантирует, что массовая сверка не задержит экстренную деактивацию пользователя?
15. Как выполнить перевод микросервисной платформы с собственного выпуска JWT на Keycloak без даунтайма (Zero-Downtime Cutover)?
