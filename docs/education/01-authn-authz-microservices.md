# Аутентификация и авторизация в микросервисах (на примере ProductsFlow)

> Глубокий теоретический и практический конспект: AuthN vs AuthZ, модели контроля доступа (**RBAC / ABAC / ReBAC**), браузерная безопасность (**Cookies/CSRF/CORS vs Bearer JWT/BFF**), **OAuth 2.0 / 2.1**, **OIDC**, анатомия JWT, алгоритм кэширования JWKS без Thundering Herd и реальная реализация в **`Identity`**, **`Catalog`**, **`Support`** и **`Order`**.

---

## 1. Базовая теория: AuthN vs AuthZ

| Критерий | Аутентификация (Authentication, **AuthN**) | Авторизация (Authorization, **AuthZ**) |
| --- | --- | --- |
| Главный вопрос | **«Кто ты?»** (подтверждение личности субъекта) | **«Что тебе разрешено сделать с этим ресурсом?»** |
| HTTP-код при отказе | `401 Unauthorized` (+ заголовок `WWW-Authenticate: Bearer`) | `403 Forbidden` (или `404 Not Found`, чтобы не раскрывать существование чужого ресурса — защита от IDOR/enumeration) |
| Что проверяется | Криптографическая подпись, издатель (`iss`), аудитория (`aud`), срок жизни (`exp`, `nbf`, `iat`), привязка субъекта (`sub`, `pf_user_id`) | Членство в tenant, владение товаром, актуальная роль администратора, статус активности (`is_active`), бизнес-инварианты |
| Где выполняется в ProductsFlow | Локально в каждом API (`JwksAccessTokenVerifier`) по публичным ключам Keycloak (JWKS) | Внутри конкретного доменного сервиса (`Catalog`, `Identity`, `Support`, `Order`) по его авторитетным данным в БД |

### Почему нельзя смешивать AuthN и AuthZ в одном JWT

Частая ошибка в микросервисах — складывать в access token роли (`admin`), список tenant и признак активности (`is_active=true`) и доверять им напрямую.

**Проблемы такого подхода:**
1. **Устаревание прав (Stale Claims):** access token живёт `180 секунд`. Если администратора лишили прав или владельца деактивировали на 10-й секунде, токен останется криптографически валидным ещё 170 секунд.
2. **Раздувание токена (Token Bloat):** при сотнях tenant или fine-grained прав JWT перестаёт помещаться в HTTP-заголовки (типичный лимит Nginx/Envoy/Ingress — 8–16 КБ → ошибка `431 Request Header Fields Too Large`).
3. **Размытие границ контекста (Bounded Context):** IdP (Keycloak) не знает, какому товару в `Catalog` принадлежит конкретный владелец, какой заказ принадлежит покупателю в `Order`, и к какому tenant привязана карточка.
4. **Сложность эволюции:** добавление нового бизнес-права требует менять схему мапперов IdP и перевыпускать токены пользователям.

**Железное правило ProductsFlow:**
- **JWT отвечает только за идентичность** (проверенный доменный UUID из защищённого клейма `pf_user_id` + правильная аудитория `aud`).
- **Роль, email и tenant из JWT никогда не используются для принятия решений о доступе.**

---

## 2. Модели авторизации: RBAC vs ABAC vs ReBAC

| Модель | Идея | Пример правила | Плюсы и минусы |
| --- | --- | --- | --- |
| **RBAC** (Role-Based Access Control) | Права привязаны к ролям (`Admin`, `SupportAgent`, `User`), пользователь получает роль | «Только `Role.Admin` может вызвать `PATCH /deactivate`» | Проста и понятна, но плохо выражает владение конкретной сущностью («редактировать *только свой* товар») → приводит к «взрыву ролей» |
| **ABAC** (Attribute-Based Access Control) | Политика вычисляется по атрибутам субъекта, ресурса, действия и контекста (время, IP, статус) | `subject.isActive && resource.status != Archived && subject.tenantId == resource.tenantId` | Очень гибкая, но сложнее аудировать («кому сейчас доступен ресурс X?») |
| **ReBAC** (Relationship-Based, Google Zanzibar / SpiceDB / OpenFGA) | Доступ определяется графом отношений (`user --member--> tenant --owns--> product`) | «Разрешить, если есть путь `user → editor → folder → doc`» | Идеальна для иерархий прав (Google Docs), но добавляет отдельный сервис графа и задачу синхронизации кортежей |

### Гибридная модель AuthZ в ProductsFlow
ProductsFlow намеренно не тащит внешний движок ReBAC/UMA, а сочетает **RBAC + Ownership (ABAC) + Tenant Membership** локально в каждом домене:
1. **`Identity`:** чистый RBAC + состояние аккаунта (`actor is { IsActive: true, Role: Role.Admin }`) + запрет самодеактивации/нарушения инвариантов.
2. **`Catalog` (`ProductAuthorizer` + `CatalogTenantContext`):**
   - Проверка членства `(tenant_id, actor_id)` в `catalog_tenant_memberships`.
   - Проверка активности владельца в локальной проекции `owner_read_model` под строчной блокировкой.
   - Проверка владения ресурсом (`product.OwnerId == actorId` или актуальная роль `Admin`).
3. **`Support` (`SupportIdentityGateway`):**
   - Загрузка актуального `{ id, role, is_active }` через `SupportKeycloakTokenExchange` → `Identity /me`.
   - Клиент видит только свои тикеты; оператор/администратор работает с доской поддержки.
4. **`Order`:** строгая ресурсная привязка корзины и заказов к `user_id` субъекта (`cart.UserId == actorId`).

---

## 3. Stateful Sessions vs Stateless JWT и браузерная безопасность

### Сравнение моделей хранения состояния сессии

| Подход | Как работает | Плюсы | Минусы |
| --- | --- | --- | --- |
| **Stateful Session / Opaque Token + Introspection** | Клиент шлёт непрозрачный ID сессии; сервис на каждом запросе спрашивает Redis/БД/IdP (`RFC 7662`) | Мгновенный отзыв доступа; малый размер куки/токена | Единая точка отказа и лишний сетевой хоп на каждом запросе; сложнее масштабировать p99 |
| **Чистый Stateless JWT** | Сервис проверяет подпись локально по кэшу JWKS без сети | Минимальная задержка, автономность сервисов | Невозможно мгновенно отозвать уже выданный токен до `exp` |
| **Гибрид A+B+C (ProductsFlow)** | Локальная проверка короткоживущего RS256 JWT (`180s`) + локальная проекция `owner_read_model` + транзакционный барьер записи в БД + редкий запрос `/me` (Token Exchange) + принудительный отзыв сессий в Keycloak | Горячий путь не ходит в Keycloak; деактивация **мгновенно** закрывает бизнес-записи даже при ещё живом JWT | Требует аккуратного протокола синхронизации (Outbox, Inbox, HMAC-подтверждения, версионирование) |

### Cookies + CSRF + CORS vs Bearer JWT в браузере (частый вопрос на Senior!)

| Аспект | Сессионные Cookies (`Set-Cookie`) | Bearer JWT (`Authorization: Bearer ...`) | BFF (Backend-for-Frontend) |
| --- | --- | --- | --- |
| **Хранение в браузере** | `HttpOnly; Secure; SameSite=Lax/Strict` (JS не имеет доступа!) | **Никогда не в `localStorage`!** (уязвимо к XSS). Только в оперативной памяти JS + Refresh Rotation | Токены хранятся на BFF-сервере; браузер получает только `HttpOnly` cookie |
| **Уязвимость к XSS** | Украсть токен напрямую нельзя, но XSS всё равно может делать запросы от имени пользователя | XSS может прочитать токен из JS-памяти (поэтому нужен строгий CSP и короткий TTL `180s`) | Минимальная поверхность утечки refresh token |
| **Уязвимость к CSRF** | **Да!** Браузер шлёт куки автоматически на кросс-сайтовых запросах → нужен `SameSite=Lax/Strict` + Anti-CSRF токен (Double Submit / Synchronizer Token) | **Нет!** Браузер никогда не подставляет заголовок `Authorization` автоматически | Требует CSRF-защиту между браузером и BFF (`SameSite` + кастомный заголовок / Origin check) |
| **CORS** | Требует `Access-Control-Allow-Credentials: true` и явного `Origin` (`*` запрещён!) | Preflight `OPTIONS` из-за кастомного заголовка `Authorization` | Нет кросс-доменных вызовов, если BFF на том же origin |

> **Запомнить для собеседования:** **CORS — это НЕ защита сервера от атак** (curl и злоумышленники игнорируют CORS); CORS — это политика **браузера** (Same-Origin Policy), которая не даёт чужому сайту прочитать ответ вашего API от имени залогиненного пользователя.

---

## 4. OAuth 2.0 → OAuth 2.1, OIDC и модель угроз (RFC 6819 / RFC 9700)

- **OAuth 2.0 (`RFC 6749`)** — протокол **делегированного доступа** (выдаёт `access_token` для вызова API).
- **OpenID Connect (OIDC)** — слой **идентификации** поверх OAuth 2.0 (добавляет `id_token`, OIDC Discovery `/.well-known/openid-configuration`, стандартизированные claims `sub`, `iss`, `aud` и JWKS).
- **OAuth 2.1 (Security Best Current Practice, RFC 9700)** закрепляет всё, что уже внедрено в ProductsFlow:
  1. **Implicit Flow (`response_type=token`) удалён:** access token в URL-фрагменте утекает через историю браузера, `Referer`, логи прокси и расширения.
  2. **Resource Owner Password Credentials (`grant_type=password`) удалён:** клиент видит сырой пароль пользователя (ломает MFA, SSO и принцип делегирования).
  3. **PKCE (`S256`) обязателен** для всех клиентов (защита от перехвата `authorization_code` и Code Injection).
  4. **Точное посимвольное совпадение `redirect_uri`** (никаких wildcard `*` — защита от Open Redirector и утечки `code`).
  5. **Sender-Constrained или Refresh Token Rotation** для публичных клиентов: в ProductsFlow включена одноразовая ротация (`revokeRefreshToken=true`, `refreshTokenMaxReuse=0`) — повторное использование украденного refresh token немедленно аннулирует всю цепочку сессии (**Replay Detection**).

### Четыре Grant Types, используемые в ProductsFlow

1. **Authorization Code Flow + PKCE S256 (`RFC 7636`)** — для SPA (`catalog-web`, `support-web`, `order-web`, `identity-admin-web`).
   - Клиент генерирует случайный `code_verifier`, шлёт `code_challenge = BASE64URL(SHA256(code_verifier))` в `/auth`, а при обмене `code` на токен предъявляет исходный `code_verifier`.
2. **Refresh Token Rotation** — обновление короткоживущего `180s` access token без повторного ввода пароля.
3. **Standard Token Exchange V2 (`RFC 8693`)** — межсервисное делегирование (`catalog-api` / `support-api` → `identity-profile`) с узкой аудиторией и проверкой `azp`.
4. **Client Credentials (`grant_type=client_credentials`)** — машинная аутентификация (M2M) без пользователя: **только** `Identity.Host.Worker` (`identity-revocation`, scope `kc-admin-api`).

---

## 5. Анатомия JWT, `JwksAccessTokenVerifier` и защита от Thundering Herd

JWT состоит из трёх Base64Url-частей: `Header.Payload.Signature`.
- **Важно:** Base64Url — это **кодирование, а не шифрование (JWS, не JWE)**! Любой перехвативший токен может прочитать Payload, поэтому в JWT **нельзя** класть секреты, пароли и чувствительные PII.
- **RS256 (асимметричная подпись):** подписывает только Keycloak приватным ключом; проверяет любой сервис публичным ключом из JWKS. При использовании симметричного `HS256` компрометация **любого** микросервиса (например, `Support`) позволила бы злоумышленнику подделывать токены администратора для `Identity`!

### Чек-лист строгих проверок в `libs/ProductsFlow.Security.Identity/Tokens/JwksAccessTokenVerifier.cs`

1. Лимит размера токена (`<= 16 KB`) — защита от DoS-парсинга и LOH-аллокаций.
2. Жёсткий алгоритм `RS256` и наличие `kid` (`<= 256` символов) — защита от `alg=none` и algorithm confusion (RSA public key as HMAC secret).
3. OIDC Discovery проверяется строго: `issuer` в JSON обязан совпадать с настроенным, а `jwks_uri` обязан быть равен `{issuer}/protocol/openid-connect/certs` (защита от SSRF / подмены URL ключей). `AllowAutoRedirect = false`, `UseCookies = false`.
4. Ключи в JWKS фильтруются: `kty=RSA`, `KeySize >= 2048`, `use=sig`, `alg=RS256`, без дубликатов `kid`.
5. `ClockSkew = TimeSpan.Zero`: токен с `exp <= now`, `nbf > now` или `iat > now` отклоняется.
6. **Single-audience policy:** многоадресные токены (`aud: ["catalog-api", "identity-api"]`) отклоняются — токен для одного API нельзя переиспользовать в другом (защита от **Confused Deputy Attack**).
7. **Проверка `typ == "Bearer"`** — запрещает подсунуть `ID Token` или `Refresh Token` вместо `Access Token`.
8. **Уникальность клеймов:** дублирование `sub` или `pf_user_id` в одном JWT приводит к отказу (`TryReadUniqueId`).

### Алгоритм кэширования JWKS и ротации ключей (Double-Checked Locking)

Что случится при плановой ротации ключей в Keycloak, если 500 одновременных запросов увидят новый `kid`? Без защиты все 500 запросов одновременно полетят на `jwks_uri` и положат Keycloak (**Thundering Herd / Cache Stampede**).

```mermaid
flowchart TD
    REQ["Входящий HTTP-запрос с JWT (kid = K2)"] --> READ["Lock-free чтение volatile snapshot"]
    READ --> HIT{"K2 есть в snapshot<br/>и кэш не истёк?"}
    HIT -- "Да (99.99% трафика)" --> VERIFY["Локальная проверка RS256 + claims<br/>0 сетевых вызовов, 0 блокировок!"]
    HIT -- "Нет (неизвестный kid или TTL)" --> RATE{"Прошёл ли UnknownKeyRefreshInterval<br/>и FailureBackoff?"}
    RATE -- "Нет (защита от DDoS случайным kid)" --> REJECT["401 Unauthorized (без похода в Keycloak)"]
    RATE -- "Да" --> SEM["await refreshSemaphore.WaitAsync(ct)"]
    SEM --> RECHECK{"Другой поток уже успел<br/>обновить snapshot?"}
    RECHECK -- "Да (Double-Check!)" --> VERIFY
    RECHECK -- "Нет (ровно 1 поток)" --> FETCH["HTTP GET OIDC Discovery → проверка jwks_uri → GET JWKS"]
    FETCH --> OK{"Успешно?"}
    OK -- "Да" --> SWAP["Атомарная замена volatile snapshot<br/>(старые + новые ключи) + Release"] --> VERIFY
    OK -- "Нет" --> BACKOFF["Записать FailureBackoff + Release"] --> REJECT
```

---

## 6. Сквозной пайплайн AuthN + AuthZ по микросервисам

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

### Сравнение Auth-пайплайнов в `Catalog`, `Support` и `Identity`

| Сервис | Входящая `aud` | Откуда берётся актуальная роль / `is_active` | Дополнительные границы безопасности |
| --- | --- | --- | --- |
| **`Catalog`** | `catalog-api` | Локальный `owner_read_model` (горячий путь) + `KeycloakIdentityTokenExchange` → `Identity /me` (холодный путь) | `X-Catalog-Tenant` (HTTP + gRPC) → `catalog_tenant_memberships` → EF Global Query Filter + префикс Redis + фильтр OpenSearch |
| **`Support`** | `support-api` | `SupportIdentityGateway` (`SupportKeycloakTokenExchange` → `Identity /me`) | Доступ к приватным аудио в MinIO/S3 только после проверки прав на тикет; Telegram grants с коротким TTL в Redis |
| **`Identity /me`** | `identity-profile` | Прямой запрос в PostgreSQL `users` | Строгий **белый список `azp`** (`catalog-api`, `support-api`) + `Cache-Control: no-store` |
| **`Identity Admin`** | `identity-api` | Прямой запрос в PostgreSQL `users` с `FOR UPDATE` | Проверка `actor is { IsActive: true, Role: Role.Admin }`, аудит всех мутаций в `user_audit_logs` |

---

## 7. Multi-Tenancy и защита от гонки деактивации и записи

### Изоляция tenant в Catalog
- HTTP и gRPC требуют заголовок `X-Catalog-Tenant` с UUID (`CatalogTenantContext`).
- Для аутентифицированного пользователя проверяется запись `(tenant_id, user_id)` в `catalog_tenant_memberships`.
- Пулируемый `DbContext` (`AddPooledDbContextFactory`) получает `tenant_id` на время запроса и **обязательно сбрасывает** его перед возвратом в пул (иначе возможна межтенантная утечка данных — **Cross-Tenant Data Leak**!).
- Глобальные фильтры EF изолируют товары, изображения и аудит; ключи Redis и запросы OpenSearch также включают `tenant_id`.

### Гонка (Race Condition): «Деактивация vs Параллельная запись товара»

Представим: владелец нажал «Сохранить товар» в ту же миллисекунду, когда проектор деактивации записывает `is_active = false` в `owner_read_model`.

**Как решено в ProductsFlow:**
Обе операции берут **строчную блокировку на одну и ту же строку** в `owner_read_model`:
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
1. В `Catalog`: `catalog_tenant_memberships` → `owner_read_model` (строка инициатора) → товар и head потока событий.
2. В `Identity` (`IdentityDeactivationService`, `IdentityReactivationService`): при блокировке двух пользователей (`actorId` и `userId`) порядок детерминирован по `actorId.CompareTo(userId) < 0` — два одновременных администратора не могут поймать deadlock.

---

## 8. Матрица угроз (OWASP API Security) и защита в ProductsFlow

| Атака | Как работает | Защита в ProductsFlow |
| --- | --- | --- |
| **Token Replay / Confused Deputy** | Токен для `catalog-api` отправляют в `identity-api` или `support-api` | У каждого сервиса единственная уникальная аудитория `aud`; многоадресные токены запрещены |
| **Privilege Escalation через `/me`** | Браузерный клиент или `order-api` пытается вызвать `/api/v1/users/me` | `/me` требует `aud=identity-profile` **и** `azp` из белого списка (`catalog-api`, `support-api`) |
| **Подмена `pf_user_id` пользователем** | Пользователь редактирует свой атрибут профиля в Keycloak на UUID администратора | В `declarative-user-profile` просмотр и редактирование `pf_user_id` разрешены только `admin` |
| **Algorithm Confusion (`alg=none` / HS256)** | Злоумышленник подписывает токен публичным ключом как HMAC-секретом | `ValidAlgorithms = [RS256]` + проверка `header.Alg == RS256` и `kty=RSA`, `KeySize >= 2048` |
| **JWKS SSRF / Key Injection** | Подмена `jwks_uri` в discovery или редирект на сервер атакующего | Жёсткая проверка `jwks_uri == issuer + "/protocol/openid-connect/certs"`, `AllowAutoRedirect = false`, `UseCookies = false` |
| **JWKS DoS (Random `kid` Flood)** | Злоумышленник шлёт тысячи запросов со случайными `kid`, заставляя API долбить IdP | Ограничение `UnknownKeyRefreshInterval` + `FailureBackoff` + сериализация через `SemaphoreSlim(1, 1)` |
| **BOLA / IDOR (Broken Object Level AuthZ)** | Пользователь меняет `productId` / `orderId` / `ticketId` в URL на чужой UUID | Обязательная проверка `OwnerId` / `UserId` + `tenant_id` в доменном слое и EF Global Filters |
| **Header Spoofing & Log Injection** | Внешний клиент шлёт `X-User-Id`, `X-User-Role` или `\r\n` в `X-Request-ID` | `RequestContextMiddleware` игнорирует `X-User-*`, отбрасывает control-символы в `X-Request-ID` |
| **Cache-Control Leak** | Прокси кэширует ответ `/api/v1/users/me` или статус деактивации | На всех ответах `IdentityApi` выставляется `Cache-Control: no-store` |

---

## 9. Вопросы для самопроверки и собеседования (15 вопросов)

1. Чем отличается `401 Unauthorized` от `403 Forbidden`, и в каких случаях вместо `403` лучше вернуть `404`? *(Защита от перебора/enumeration чужих ресурсов.)*
2. Почему роли и `is_active` нельзя брать напрямую из JWT для принятия решений о доступе? *(Stale claims до `exp`, раздувание токена, нарушение границ контекста.)*
3. В чём различие **RBAC**, **ABAC** и **ReBAC**, и как они скомбинированы в ProductsFlow?
4. Почему хранение JWT в `localStorage` опасно, чем отличается модель угроз Cookies (CSRF) от Bearer JWT (XSS), и зачем нужен паттерн BFF?
5. Почему **CORS** не защищает ваш API от прямых запросов злоумышленника, и что именно он защищает?
6. Почему в OAuth 2.1 удалены Implicit Flow и Password Grant, а PKCE (`S256`) стал обязательным?
7. Почему асимметричная подпись `RS256` предпочтительнее `HS256` в микросервисной архитектуре?
8. Что такое **Algorithm Confusion Attack** и **Confused Deputy Attack**, и какие конкретные проверки в `JwksAccessTokenVerifier` их закрывают?
9. Зачем проверять клейм `typ == "Bearer"` и запрещать дубликаты `sub` / `pf_user_id`?
10. Как решается проблема мгновенного отзыва прав в системе с локальной проверкой Stateless JWT (гибрид A+B+C)?
11. Как `JwksAccessTokenVerifier` одновременно защищается от **Thundering Herd** при плановой ротации ключей и от **DoS-атаки случайными `kid`**?
12. Почему проверка `aud` **и** `azp` критична на `GET /api/v1/users/me`, если все токены подписаны одним и тем же realm Keycloak?
13. Как предотвратить гонку между параллельной записью товара и деактивацией владельца в реляционной БД?
14. Какую критическую опасность несёт пулирование `DbContext` (`AddPooledDbContextFactory`) в Multi-Tenant приложении? *(Утечка `tenant_id` между запросами без обязательного сброса состояния.)*
15. Почему в `IdentityDeactivationService` строки `actorId` и `userId` блокируются в порядке `actorId.CompareTo(userId) < 0`?
