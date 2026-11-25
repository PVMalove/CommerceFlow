# Аутентификация и авторизация в микросервисах (на примере ProductsFlow)

> Цель этого конспекта — разобрать фундаментальную теорию AuthN/AuthZ, OAuth 2.0, OpenID Connect и JWT, а затем показать, **как именно эти принципы реализованы в микросервисах `Identity`, `Catalog`, `Support` и `Order`**, какие гонки и атаки возникают в распределённой системе и как они закрываются.

---

## 1. Базовая теория: AuthN vs AuthZ

| Критерий | Аутентификация (Authentication, **AuthN**) | Авторизация (Authorization, **AuthZ**) |
| --- | --- | --- |
| Главный вопрос | **«Кто ты?»** (подтверждение личности субъекта) | **«Что тебе разрешено сделать с этим ресурсом?»** |
| HTTP-код при отказе | `401 Unauthorized` (+ заголовок `WWW-Authenticate: Bearer`) | `403 Forbidden` (или `404 Not Found`, чтобы не раскрывать существование чужого ресурса) |
| Что проверяется | Криптографическая подпись, издатель (`iss`), аудитория (`aud`), срок жизни (`exp`, `nbf`, `iat`), привязка субъекта (`sub`, `pf_user_id`) | Членство в tenant, владение товаром, актуальная роль администратора, статус активности (`is_active`), бизнес-инварианты |
| Где выполняется в ProductsFlow | Локально в каждом API (`JwksAccessTokenVerifier`) по публичным ключам Keycloak (JWKS) | Внутри конкретного доменного сервиса (`Catalog`, `Identity`, `Support`) по его авторитетным данным в БД |

### Почему нельзя смешивать AuthN и AuthZ в одном JWT

Частая ошибка в микросервисах — складывать в access token роли (`admin`), список tenant и признак активности (`is_active=true`) и доверять им напрямую.

**Проблемы такого подхода:**
1. **Устаревание прав (Stale Claims):** access token живёт `180 секунд`. Если администратора лишили прав или владельца деактивировали на 10-й секунде, токен останется криптографически валидным ещё 170 секунд.
2. **Раздувание токена:** при сотнях tenant или прав JWT перестаёт помещаться в HTTP-заголовки (обычно лимит прокси 8–16 КБ).
3. **Размытие границ контекста (Bounded Context):** IdP (Keycloak) не знает, какому товару в `Catalog` принадлежит конкретный владелец и к какому tenant привязана карточка.

**Правило ProductsFlow:**
- **JWT отвечает только за идентичность** (проверенный доменный UUID из защищённого клейма `pf_user_id` + правильная аудитория `aud`).
- **Роль, email и tenant из JWT никогда не используются для принятия решений о доступе.**

---

## 2. Stateful Sessions vs Stateless JWT

| Подход | Как работает | Плюсы | Минусы |
| --- | --- | --- | --- |
| **Stateful Session / Opaque Token + Introspection** | Клиент шлёт непрозрачный ID сессии; сервис на каждом запросе спрашивает Redis/БД/IdP (`RFC 7662`) | Мгновенный отзыв доступа | Единая точка отказа и лишний сетевой хоп на каждом запросе; сложнее масштабировать p99 |
| **Чистый Stateless JWT** | Сервис проверяет подпись локально по кэшу JWKS без сети | Минимальная задержка, автономность сервисов | Невозможно мгновенно отозвать уже выданный токен до `exp` |
| **Гибрид A+B+C (выбран в ProductsFlow)** | Локальная проверка короткоживущего RS256 JWT (`180s`) + локальная проекция `owner_read_model` + транзакционный барьер записи в БД + редкий запрос `/me` (Token Exchange) + принудительный отзыв сессий в Keycloak | Горячий путь не ходит в Keycloak; деактивация **мгновенно** закрывает бизнес-записи даже при ещё живом JWT | Требует аккуратного протокола синхронизации (Outbox, Inbox, HMAC-подтверждения, версионирование) |

---

## 3. OAuth 2.0 и OpenID Connect (OIDC): протоколы и потоки

- **OAuth 2.0 (`RFC 6749`)** — протокол **делегированного доступа** (выдаёт `access_token` для вызова API от имени пользователя или сервиса).
- **OpenID Connect (OIDC)** — слой **идентификации** поверх OAuth 2.0 (добавляет `id_token`, OIDC Discovery `/.well-known/openid-configuration`, стандартизированные claims `sub`, `iss`, `aud` и JWKS).

### Основные Grant Types, используемые в ProductsFlow

1. **Authorization Code Flow + PKCE S256 (`RFC 7636`)** — для публичных SPA/браузерных клиентов (`catalog-web`, `support-web`, `order-web`, `identity-admin-web`).
   - Публичный клиент не может хранить `client_secret` в браузере.
   - Перед редиректом клиент генерирует случайный `code_verifier`, вычисляет `code_challenge = BASE64URL(SHA256(code_verifier))` и отправляет его в `/auth`.
   - При обмене `code` на токены клиент предъявляет исходный `code_verifier` — перехват `code` злоумышленником бесполезен.
   - Implicit Flow (`response_type=token`) и Password Grant (`grant_type=password`) в production **запрещены** (в `productsflow-realm.json` оба отключены).
2. **Refresh Token Rotation (`revokeRefreshToken=true`, `refreshTokenMaxReuse=0`)**:
   - Каждый `refresh_token` одноразовый. Повторная попытка использовать уже обменянный refresh token указывает на компрометацию и обрывает сессию.
3. **Standard Token Exchange V2 (`RFC 8693`)** — для межсервисного делегирования (`catalog-api` / `support-api` → `identity-profile`).
   - Сервис обменивает входящий пользовательский токен своей аудитории на узкий токен с аудиторией `identity-profile` и `azp=<имя-сервиса>` (без refresh token).
4. **Client Credentials (`grant_type=client_credentials`)** — для машинной аутентификации (M2M) без пользователя.
   - Используется исключительно `Identity.Host.Worker` (клиент `identity-revocation`) для доступа к Admin REST API Keycloak со scope `kc-admin-api`.

---

## 4. Анатомия JWT и строгие проверки в `JwksAccessTokenVerifier`

JWT состоит из трёх Base64Url-частей: `Header.Payload.Signature`.

- **Header:** `{ "alg": "RS256", "typ": "JWT", "kid": "key-id-2026" }`
- **Payload (Claims):**
  - `iss` (Issuer) — точный HTTPS URL realm, например `https://sso.example.test/realms/productsflow`
  - `sub` (Subject) — UUID субъекта внутри IdP
  - `pf_user_id` — защищённый административно управляемый доменный UUID пользователя в PostgreSQL Identity
  - `aud` (Audience) — **строго один** получатель (`catalog-api`, `support-api`, `order-api`, `identity-api`, `identity-profile`)
  - `azp` (Authorized Party) — `client_id`, которому выдан токен (проверяется белым списком на `/api/v1/users/me`)
  - `typ` — в Keycloak access token равен `"Bearer"` (защищает от подсовывания `ID` или `Refresh` токена!)
  - `jti` — уникальный идентификатор токена
  - `exp`, `nbf`, `iat` — временные границы жизни токена
- **Signature:** асимметричная подпись **RS256** (RSA + SHA-256).
  - Подписывает только Keycloak своим **приватным** ключом.
  - Проверяет любой микросервис **публичным** ключом из JWKS (`/.well-known/openid-configuration` → `jwks_uri`). Сервисам **не нужен** общий секрет (в отличие от симметричного HS256, где компрометация одного микросервиса позволяет подделывать токены для всей платформы).

### Чек-лист проверок в `libs/ProductsFlow.Security.Identity/Tokens/JwksAccessTokenVerifier.cs`

1. Лимит размера токена (`<= 16 KB`) — защита от DoS-парсинга.
2. Жёсткий алгоритм `RS256` и наличие `kid` (`<= 256` символов) — защита от `alg=none` и algorithm confusion (RSA public key as HMAC secret).
3. OIDC Discovery проверяется строго: `issuer` в JSON обязан совпадать с настроенным, а `jwks_uri` обязан быть равен `{issuer}/protocol/openid-connect/certs` (защита от SSRF / подмены URL ключей). Редиректы HTTP отключены (`AllowAutoRedirect = false`).
4. Ключи в JWKS фильтруются: `kty=RSA`, `KeySize >= 2048`, `use=sig`, `alg=RS256`, без дубликатов `kid`.
5. `ClockSkew = TimeSpan.Zero`: токен с `exp <= now`, `nbf > now` или `iat > now` отклоняется.
6. **Single-audience policy:** многоадресные токены (`aud: ["catalog-api", "identity-api"]`) отклоняются — токен для одного API нельзя переиспользовать в другом (защита от *Confused Deputy Attack*).
7. **Уникальность клеймов:** дублирование `sub` или `pf_user_id` в одном JWT приводит к отказу (`TryReadUniqueId`).
8. **Защита от кэш-шторма (Thundering Herd):** кэш ключей хранится через `volatile KeySnapshot`, обновление сериализуется через `SemaphoreSlim(1, 1)`, а повторная загрузка по неизвестному `kid` или после сетевого сбоя ограничена интервалами `UnknownKeyRefreshInterval` и `FailureBackoff`.

---

## 5. Полный сквозной пайплайн AuthN + AuthZ в ProductsFlow

```mermaid
sequenceDiagram
    autonumber
    participant Client as Браузер (catalog-web)
    participant Catalog as Catalog API
    participant JWKS as Локальный кэш JWKS
    participant DB as Catalog Write DB
    participant KC as Keycloak (Token Exchange)
    participant IdAPI as Identity API (/me)

    Client->>Catalog: POST /api/v1/products<br/>Authorization: Bearer JWT(aud=catalog-api)<br/>X-Catalog-Tenant: tenant-uuid
    Catalog->>JWKS: Проверка RS256, iss, aud=catalog-api, exp, pf_user_id
    JWKS-->>Catalog: actorId = pf_user_id (локально, без сети)

    alt Холодный путь (владельца нет в owner_read_model или нужна свежая роль)
        Catalog->>KC: Standard Token Exchange<br/>subject_token + client_secret(catalog-api) → aud=identity-profile
        KC-->>Catalog: Profile JWT (aud=identity-profile, azp=catalog-api)
        Catalog->>IdAPI: GET /api/v1/users/me (Bearer Profile JWT)
        IdAPI-->>Catalog: { id, role, is_active }
    end

    Note over Catalog,DB: Write-транзакция в Catalog (стабильный порядок блокировок!)
    Catalog->>DB: 1. Lock catalog_tenant_memberships (tenant_id, actorId)
    Catalog->>DB: 2. Lock owner_read_model (actorId) FOR UPDATE / UPDLOCK
    alt owner.is_active == false
        DB-->>Catalog: Отказ (403 Forbidden) даже при валидном JWT!
        Catalog-->>Client: 403 Forbidden
    else owner.is_active == true
        Catalog->>DB: 3. Lock product & event stream head → Save + Audit + Outbox
        DB-->>Catalog: Commit
        Catalog-->>Client: 201 Created
    end
```

---

## 6. Multi-Tenancy и защита от гонки деактивации и записи

### Изоляция tenant в Catalog
- HTTP и gRPC требуют заголовок `X-Catalog-Tenant` с UUID.
- Для аутентифицированного пользователя проверяется запись `(tenant_id, user_id)` в `catalog_tenant_memberships`.
- Пулируемый `DbContext` получает `tenant_id` на время запроса и сбрасывает его перед возвратом в пул. Глобальные фильтры EF изолируют товары, изображения и аудит; ключи Redis и запросы OpenSearch также включают `tenant_id`.

### Гонка (Race Condition): «Деактивация vs Параллельная запись товара»

Представим: владелец нажал «Сохранить товар» в ту же миллисекунду, когда проектор деактивации записывает `is_active = false` в `owner_read_model`.

**Как решено в ProductsFlow:**
Обе операции (запись товара и проектор деактивации) берут **строчную блокировку на одну и ту же строку** в `owner_read_model`:
- PostgreSQL: `SELECT ... FOR UPDATE`
- SQL Server: `WITH (UPDLOCK, ROWLOCK)`

```mermaid
sequenceDiagram
    participant WriteTx as Транзакция записи Catalog
    participant Row as owner_read_model[user_id]
    participant DeactTx as Проектор деактивации Catalog

    DeactTx->>Row: BEGIN + LOCK ROW (FOR UPDATE / UPDLOCK)
    WriteTx->>Row: BEGIN + LOCK ROW (ждёт освобождения блокировки)
    DeactTx->>Row: UPDATE is_active = false + Outbox(barrier_committed)
    DeactTx->>Row: COMMIT (освобождает блокировку)
    Note over WriteTx,Row: WriteTx получает блокировку и перечитывает свежую строку
    WriteTx->>Row: Видит is_active == false → ROLLBACK (403 Forbidden)
```

**Результат:** после коммита барьера в write-БД Catalog **ни одна** конкурирующая запись от имени владельца не может проскочить — даже если её HTTP-запрос начался до деактивации и нёс валидный JWT.

**Порядок захвата блокировок (защита от Deadlock):**
Всегда строго фиксированный:
1. `catalog_tenant_memberships`
2. `owner_read_model` (строка инициатора)
3. Товар и head потока событий

В `IdentityDeactivationService` и `IdentityReactivationService` при блокировке двух пользователей (`actorId` и `userId`) порядок детерминирован по `actorId.CompareTo(userId) < 0` — два одновременных администратора не могут поймать deadlock.

---

## 7. Типичные атаки и как они закрыты в проекте

| Атака | Как работает | Защита в ProductsFlow |
| --- | --- | --- |
| **Token Replay / Confused Deputy** | Токен для `catalog-api` отправляют в `identity-api` или `support-api` | У каждого сервиса единственная уникальная аудитория `aud`; многоадресные токены запрещены |
| **Privilege Escalation через `/me`** | Браузерный клиент или `order-api` пытается вызвать `/api/v1/users/me` | `/me` требует `aud=identity-profile` **и** `azp` из белого списка (`catalog-api`, `support-api`) |
| **Подмена `pf_user_id` пользователем** | Пользователь редактирует свой атрибут профиля в Keycloak на UUID администратора | В `declarative-user-profile` просмотр и редактирование `pf_user_id` разрешены только `admin` |
| **Algorithm Confusion (`alg=none` / HS256)** | Злоумышленник подписывает токен публичным ключом как HMAC-секретом | `ValidAlgorithms = [RS256]` + проверка `header.Alg == RS256` и `kty=RSA` |
| **JWKS SSRF / Key Injection** | Подмена `jwks_uri` в discovery или редирект на сервер атакующего | Жёсткая проверка `jwks_uri == issuer + "/protocol/openid-connect/certs"`, `AllowAutoRedirect = false`, `UseCookies = false` |
| **Header Spoofing & Log Injection** | Внешний клиент шлёт `X-User-Id`, `X-User-Role` или `\r\n` в `X-Request-ID` | `RequestContextMiddleware` игнорирует `X-User-*`, проверяет control-символы в `X-Request-ID` и подменяет их на новый UUID |
| **Cache-Control Leak** | Прокси кэширует ответ `/api/v1/users/me` или статус деактивации | На всех ответах `IdentityApi` выставляется `Cache-Control: no-store` |

---

## 8. Вопросы для самопроверки и собеседования

1. Чем отличается `401 Unauthorized` от `403 Forbidden`, и в каких случаях вместо `403` лучше вернуть `404`?
2. Почему асимметричная подпись `RS256` предпочтительнее `HS256` в микросервисной архитектуре?
3. Зачем нужен `PKCE (S256)` для публичных SPA-клиентов в Authorization Code Flow?
4. Почему проверка `aud` и `azp` критична, если все токены подписаны одним и тем же realm Keycloak?
5. Как решается проблема отзыва прав, если микросервисы проверяют JWT локально без запросов в IdP?
6. Что такое Thundering Herd при ротации ключей JWKS и как его предотвращает `JwksAccessTokenVerifier`?
7. Как предотвратить гонку между параллельной записью ресурса и деактивацией пользователя в реляционной БД?
8. Почему в `IdentityDeactivationService` строки `actorId` и `userId` блокируются в порядке `actorId.CompareTo(userId) < 0`?
