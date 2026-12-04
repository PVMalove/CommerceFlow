# Безопасность и периметр API: Keycloak Token Exchange (RFC 8693) и порядок Middleware

Конспект по защите внешнего и внутреннего периметра микросервисов на ASP.NET Core: обмен токенов по спецификации RFC 8693, изоляция Web-сессий через BFF и Redis (`AES-256-GCM`), порядок `UseForwardedHeaders` (встроить в конвейер обработку прокси-заголовков — префикс Use* в ASP.NET Core зарезервирован строго за Middleware) строго до `UseRateLimiter` и защита от DDoS / IP-спуфинга.

## 1. Keycloak Token Exchange (RFC 8693)

**Суть.** **Keycloak Token Exchange (RFC 8693)** — механизм OAuth 2.0, позволяющий микросервису обменять входящий токен клиента на новый токен с сужением целевой аудитории (`audience`) и скоупа прав на каждом сетевом хопе. Это предотвращает атаку **Confused Deputy**, при которой скомпрометированный внутренний сервис переиспользует «широкий» токен пользователя для вызова других критичных API (например, Payment или Billing).

### Почему опасен простой проброс токена (Pass-through)

- В исходном токене указан широкий `aud` (или wildcard) — взлом Catalog API дал бы злоумышленнику доступ к Payment API от имени пользователя.
- Теряется аудит того, какой именно сервис-посредник совершил вызов.

### Механика протокола RFC 8693

Сервис-посредник (`deal-service`) отправляет POST-запрос в token endpoint Keycloak:

```http
POST /realms/{realm}/protocol/openid-connect/token HTTP/1.1
Content-Type: application/x-www-form-urlencoded

grant_type=urn:ietf:params:oauth:grant-type:token-exchange
&client_id=deal-service
&client_secret=deal-service-secret
&subject_token={incoming_jwt}
&subject_token_type=urn:ietf:params:oauth:token-type:access_token
&audience=catalog-service
&requested_token_type=urn:ietf:params:oauth:token-type:access_token
```

- Keycloak проверяет политики доверия (Permissions) и выпускает новый JWT, где `aud = catalog-service` (любой другой сервис вернёт `401`/`403`), а в клеймах `sub` и `azp` / `act` зафиксированы и исходный пользователь, и посредник.
- **Разделение AuthN и AuthZ:** валидный JWT подтверждает подлинность субъекта (AuthN), а проверку прав на конкретный `DealId` (идентификатор сделки/брони — явное имя сущности перед Id предотвращает перепутывание двух Guid-параметров местами) выполняет целевой сервис.

### Кейс в лизинговой ERP

- **Внешний контур (Web BFF):** браузер менеджера авторизовывался через OIDC Authorization Code + PKCE (S256). BFF хранил сессию в Redis в зашифрованном виде (`AES-256-GCM`) и выдавал браузеру cookie `HttpOnly; Secure; SameSite=Lax` — токены вообще не попадали в JavaScript.
- **Внутренний контур:** в цепочке `BFF → Deal API → Catalog API` токены обменивались с сужением `aud`.
- **Single-Flight кэш токенов:** чтобы не нагружать Keycloak подписью JWT на каждый RPC, обменянные токены кэшировались в памяти сервиса по ключу `SHA-256(incoming_token) + target_audience` с `TTL = token.exp - 60s`.
- **Отзыв прав:** при увольнении сотрудника удалялась сессия в Redis, а локальный кэш прав и токенов по подам сбрасывался через PostgreSQL `LISTEN/NOTIFY`.

### Компромиссы и отказ Keycloak

- **Нагрузка на CPU Keycloak:** каждый обмен — криптографическая подпись нового JWT; без локального Single-Flight кэша Keycloak быстро становится узким местом.
- **Отказ Keycloak:** уже закэшированные токены продолжают работать до истечения TTL, а на вызовы к Keycloak вешается Circuit Breaker.
- **Рост заголовка `Authorization`:** при длинных цепочках делегирования (`A → B → C → D`) вложенные структуры `act` раздувают размер HTTP/gRPC-заголовков.

## 2. Порядок Middleware: `ForwardedHeaders` строго до `RateLimiter`

**Суть.** В продакшене перед ASP.NET Core (Kestrel) всегда стоит прокси, балансировщик, Cloudflare или Ingress-контроллер Kubernetes. Прямое TCP-соединение к Kestrel устанавливает именно прокси, поэтому `HttpContext.Connection.RemoteIpAddress` равен внутреннему IP прокси (например, `10.244.0.1`), а реальный IP клиента передаётся в заголовке `X-Forwarded-For` (доверенные подсети прокси — только от них API принимает заголовок X-Forwarded-For, защищаясь от подделки IP и обхода Rate Limiter). **`UseForwardedHeaders()` обязан стоять строго до `UseRateLimiter()`**, иначе лимитер будет считать квоту по IP прокси.

### Сравнение порядка в конвейере

```text
[Запрос от Ingress: RemoteIpAddress = 10.244.0.1, X-Forwarded-For = 203.0.113.195]
                               │
                ┌──────────────┴──────────────┐
                ▼                             ▼
       НЕПРАВИЛЬНЫЙ ПОРЯДОК            ПРАВИЛЬНЫЙ ПОРЯДОК

       1. UseRateLimiter()             1. UseForwardedHeaders()
          • Читает RemoteIpAddress        • Парсит X-Forwarded-For
          • Видит IP: 10.244.0.1          • Обновляет RemoteIpAddress
          • Лимитирует ВЕСЬ трафик          на 203.0.113.195
            через Ingress!                        │
                │                                 ▼
                ▼                      2. UseRateLimiter()
       2. UseForwardedHeaders()           • Видит реальный IP 203.0.113.195
          • Слишком поздно                • Банит только атакующего
```

### Последствия неправильного порядка (Self-inflicted DoS)

- Все пользователи делят один общий счётчик лимита на IP Ingress-контроллера. Один спамер или сканер исчерпывает квоту, и API начинает возвращать `429 Too Many Requests` абсолютно всем легитимным клиентам.
- В логах и метриках источником атаки числится внутренний узел кластера, что ломает расследование инцидента.

### Защита от IP-спуфинга (`KnownNetworks` и `ForwardLimit`)

Если безоглядно доверять `X-Forwarded-For`, злоумышленник может подставить `X-Forwarded-For: 127.0.0.1` и обойти лимиты. По умолчанию `ForwardedHeadersMiddleware` доверяет только loopback; в Kubernetes нужно явно ограничить доверенную подсеть Ingress:

```csharp
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;

    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();

    // Доверяем строго подсети кластерного Ingress / внутренней сети K8s
    options.KnownNetworks.Add(new IPNetwork(IPAddress.Parse("10.244.0.0"), 16));
    options.ForwardLimit = 1; // учитываем только 1 хоп перед доверенным прокси
});
```

Параметр `ForwardLimit` (по умолчанию `1`) ограничивает число хопов, учитываемых справа в цепочке `X-Forwarded-For: fake_client, real_client, proxy`, защищая от подмены IP в начале заголовка.

## 3. Как это выглядит в БД (пример строк)

Таблица `user_permissions` (PostgreSQL — источник RBAC и источник событий `LISTEN/NOTIFY` при отзыве прав сотрудника):

| subject_id | employee_name | branch_id | role | is_active | permissions_version | revoked_at |
| --- | --- | --- | --- | --- | --- | --- |
| `sub-1042` | Иванов Алексей | `MSK-01` | `DealManager` | `true` | `3` | `NULL` |
| `sub-1087` | Петрова Елена | `SPB-02` | `RiskOfficer` | `true` | `7` | `NULL` |
| `sub-0914` | Сидоров Дмитрий | `KZN-01` | `DealManager` | `false` | `4` | `2026-12-01 16:45Z` |

## 4. Код в проекте ProductsFlow

- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/KeycloakIdentityTokenExchange.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/KeycloakIdentityTokenExchange.cs) — реализация Keycloak Token Exchange (RFC 8693) с кэшированием обменов и изоляцией аудитории.
- [`backend/libs/ProductsFlow.Security.Identity/Tokens/JwksAccessTokenVerifier.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Security.Identity/Tokens/JwksAccessTokenVerifier.cs) — строгая проверка JWT-токенов по кэшированным ключам JWKS (`iss`, `aud`, `alg`, `exp`).
- [`backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/BffSessionCipher.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/BffSessionCipher.cs) — шифрование пользовательских сессий BFF алгоритмом `AES-256-GCM` перед записью в Redis.
- [`backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Program.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Program.cs) — правильный порядок конвейера Middleware: `UseForwardedHeaders()` строго до `UseRateLimiter()` и аутентификации.
- [`backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Infrastructure/Profile/PostgresIdentityProfileInvalidationListener.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Infrastructure/Profile/PostgresIdentityProfileInvalidationListener.cs) — мгновенный сброс кэша прав сотрудника при отзыве доступа через PostgreSQL `LISTEN/NOTIFY`.

## 5. Развёрнутый рассказ для интервью (~5 минут)

> **1. Внешний периметр: BFF, OIDC PKCE и никаких JWT в браузере (~1 мин).**
> «Для браузерного кабинета мы принципиально используем паттерн **BFF (Backend for Frontend)** вместо хранения JWT в `localStorage`. Вход идёт через OIDC Authorization Code + PKCE (`S256`), полученные от Keycloak access и refresh токены BFF шифрует алгоритмом `AES-256-GCM` (`BffSessionCipher.cs`) и складывает в Redis, а браузеру выдаёт только непрозрачную cookie `HttpOnly; Secure; SameSite=Lax` с защитой от CSRF. Даже при XSS злоумышленник не сможет вытащить токены, а при увольнении сотрудника или выходе удаление ключа в Redis закрывает доступ мгновенно».
>
> **2. Межсервисный периметр: Keycloak Token Exchange (RFC 8693) (~1 мин).**
> «Внутри кластера передавать один и тот же широкий JWT-токен сквозь всю цепочку `BFF → Deal API → Catalog API` небезопасно — это открывает атаку **Confused Deputy**: если скомпрометируют один сервис, его токен подойдёт к другим. Поэтому на каждом хопе работает **Keycloak Token Exchange (RFC 8693)** (`KeycloakIdentityTokenExchange.cs`): входящий токен обменивается на новый с узкой аудиторией (`aud = catalog-api`) и минимальным набором scope. А каждый целевой сервис проверяет подпись локально по кэшированным ключам JWKS (`JwksAccessTokenVerifier.cs`), не дёргая Keycloak на каждую валидацию».
>
> **3. Производительность Token Exchange и отзыв прав (~1 мин).**
> «Очевидный вопрос — не ляжет ли Keycloak, если обменивать токен на каждый gRPC-вызов? Чтобы этого не случилось, мы кэшируем обменянные токены локально (Single-Flight по ключу `SHA-256(subject_token) + target_audience`) с TTL на 30–60 секунд меньше срока жизни токена. А для оперативного отзыва прав (увольнение или смена филиала менеджера) помимо чистки Redis-сессии работает событийный сброс локального кэша прав через PostgreSQL `LISTEN/NOTIFY` (`PostgresIdentityProfileInvalidationListener.cs`)».
>
> **4. Порядок Middleware: `UseForwardedHeaders` строго до `UseRateLimiter` (~1 мин).**
> «На уровне конвейера ASP.NET Core (`Storefront Program.cs`) есть классический баг продакшена в Kubernetes — поставить `UseRateLimiter()` *раньше* `UseForwardedHeaders()`. В таком случае Rate Limiter видит в `RemoteIpAddress` не реальный IP клиента, а внутренний IP кластерного Ingress-контроллера (`10.244.0.1`). Один-единственный бот выедает квоту, и API начинает отдавать `429 Too Many Requests` вообще всем пользователям — классический Self-Inflicted DoS. Поэтому `UseForwardedHeaders()` всегда идёт первым в пайплайне».
>
> **5. Защита от IP-спуфинга и ресурсная авторизация (~1 мин).**
> «Но просто включить `UseForwardedHeaders()` недостаточно: злоумышленник может сам прислать поддельный `X-Forwarded-For: 127.0.0.1`. Поэтому мы явно очищаем `KnownNetworks`/`KnownProxies`, добавляем только доверенную подсеть нашего Ingress и фиксируем `ForwardLimit = 1`, чтобы читать ровно один хоп справа. И последнее: валидный токен доказывает только *аутентификацию*, а право на конкретную сделку (`DealId` / филиал) всегда проверяется в целевом сервисе против BOLA/IDOR».

## 6. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `Token Exchange` | «В чём отличие Token Exchange (delegation/impersonation) от обычного Client Credentials?» | Client Credentials теряет контекст конечного пользователя (`sub`), а Token Exchange сохраняет субъект пользователя (для аудита и BOLA-проверок), сужая `audience` и `scope` под целевой сервис. |
| `ForwardedHeaders` | «Что произойдёт, если перед кластером стоит CDN (Cloudflare) + AWS ALB + Nginx Ingress (3 прокси)?» | Нужно либо настроить `ForwardLimit = 3` и добавить все доверенные диапазоны прокси в `KnownNetworks`, либо читать проверенный CDN-заголовок (например, `CF-Connecting-IP`) строго с проверкой источника. |
| `Keycloak` недоступен | «Если Keycloak лёг на 5 минут, встанет ли весь сервис?» | Уже аутентифицированные запросы продолжают проверяться по кэшированным JWKS-ключам (`JwksAccessTokenVerifier`) и кэшу обменов до истечения TTL; новые логины и refresh временно деградируют. |
| `AuthN` vs `AuthZ` | «Почему нельзя зашить все бизнес-права на конкретные договоры прямо внутрь JWT?» | JWT раздуется до десятков килобайт (превысит лимит HTTP-заголовков 8 КБ) и станет устаревшим сразу после смены прав до истечения `exp`. В JWT кладём `sub`/базовые роли, а права на ресурсы проверяем у владельца данных. |
| `CSRF` в BFF | «Достаточно ли одного `SameSite=Lax` для защиты BFF от CSRF?» | `SameSite=Lax` закрывает большинство атак, но для защиты от старых браузеров и атак с соседних поддоменов добавляем Antiforgery-токен или проверку кастомного заголовка (`X-CSRF: 1`), который браузер не шлёт без CORS preflight. |
