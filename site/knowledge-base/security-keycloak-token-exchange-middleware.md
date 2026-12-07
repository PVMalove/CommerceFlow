# Безопасность и периметр API: Keycloak Token Exchange (RFC 8693) и порядок Middleware

Конспект о защите внешнего и внутреннего периметра микросервисов на ASP.NET Core. Внутри разобраны обмен токенов по спецификации RFC 8693, изоляция Web-сессий через BFF и Redis (`AES-256-GCM`), порядок `UseForwardedHeaders` (встраивает обработку прокси-заголовков в конвейер: префикс `Use*` в ASP.NET Core зарезервирован строго за Middleware) строго до `UseRateLimiter`, а также защита от DDoS и IP-спуфинга.

## 1. Keycloak Token Exchange (RFC 8693)

**Keycloak Token Exchange (RFC 8693)** позволяет микросервису обменять входящий токен клиента на новый токен с узкой целевой аудиторией (`audience`) и минимальным набором прав на каждом сетевом хопе. Этот механизм предотвращает атаку **Confused Deputy**, при которой скомпрометированный внутренний сервис использует широкий токен пользователя для вызова других критичных API, например Payment или Billing.

### Почему опасен простой проброс токена (Pass-through)

- Исходный токен содержит широкий `aud` или wildcard. При взломе Catalog API злоумышленник сможет вызывать Payment API от имени пользователя.
- Система теряет аудит того, какой именно сервис-посредник выполнил вызов.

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

Keycloak проверяет политики доверия (Permissions) и выпускает новый JWT с `aud = catalog-service`. Любой другой сервис отклонит этот токен с ошибкой `401` или `403`. В клеймах `sub`, `azp` и `act` остаются и исходный пользователь, и сервис-посредник.

Важно разделять AuthN и AuthZ. Валидный JWT подтверждает подлинность субъекта (AuthN), а целевой сервис проверяет права доступа к конкретному `DealId` (идентификатору сделки или брони: явное имя сущности перед `Id` не даёт перепутать два `Guid`-параметра местами).

### Кейс в лизинговой ERP

- Во внешнем контуре (Web BFF) браузер менеджера проходит авторизацию через OIDC Authorization Code + PKCE (S256). BFF шифрует сессию алгоритмом `AES-256-GCM`, сохраняет её в Redis и выдаёт браузеру cookie `HttpOnly; Secure; SameSite=Lax`. Токены никогда не попадают в JavaScript.
- Во внутреннем контуре сервисы обменивают токены с сужением `aud` на каждом шаге цепочки: от BFF к Deal API, а затем к Catalog API.
- Чтобы не перегружать Keycloak криптографической подписью на каждый RPC, сервис кэширует обменянные токены в памяти (Single-Flight кэш) по ключу `SHA-256(incoming_token) + target_audience` с `TTL = token.exp - 60s`.
- При увольнении сотрудника система удаляет его сессию из Redis и рассылает сброс локального кэша прав и токенов по всем подам через PostgreSQL `LISTEN/NOTIFY`.

### Компромиссы и отказ Keycloak

- Каждый обмен требует криптографической подписи нового JWT на стороне Keycloak. Без локального Single-Flight кэша Keycloak быстро упрётся в CPU.
- При отказе Keycloak уже закэшированные токены продолжают работать до истечения TTL, а вызовы к самому Keycloak защищает Circuit Breaker.
- В длинных цепочках делегирования (A, B, C, D) вложенные структуры `act` увеличивают размер заголовка `Authorization` в HTTP и gRPC.

## 2. Порядок Middleware: `ForwardedHeaders` строго до `RateLimiter`

В продакшене перед ASP.NET Core (Kestrel) всегда стоит прокси, балансировщик, Cloudflare или Ingress-контроллер Kubernetes. Прямое TCP-соединение с Kestrel устанавливает именно прокси. Из-за этого `HttpContext.Connection.RemoteIpAddress` содержит внутренний IP прокси (например, `10.244.0.1`), а реальный IP клиента приходит в заголовке `X-Forwarded-For` (доверенные подсети прокси: только от них API принимает `X-Forwarded-For`, чтобы защититься от подделки IP и обхода Rate Limiter).

**`UseForwardedHeaders()` обязан стоять строго до `UseRateLimiter()`.** Иначе лимитер начнёт считать квоту по внутреннему IP прокси.

> **Главная ошибка:** поставить `UseRateLimiter()` раньше `UseForwardedHeaders()` в `Program.cs`. Все пользователи начнут делить один счётчик лимита на IP Ingress-контроллера (`10.244.0.1`). Один спамер или сканер исчерпает общую квоту, и API вернёт `429 Too Many Requests` всем легитимным клиентам (Self-Inflicted DoS). Ставьте `UseForwardedHeaders()` первым в конвейере и явно задавайте доверенные сети Ingress.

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

### Последствия неправильного порядка (Self-Inflicted DoS)

- Все пользователи делят один общий счётчик лимита на IP Ingress-контроллера. Один спамер исчерпывает квоту, и API начинает отдавать `429 Too Many Requests` всем легитимным клиентам.
- В логах и метриках источником атаки числится внутренний узел кластера, что мешает расследовать инцидент.

### Защита от IP-спуфинга (`KnownNetworks` и `ForwardLimit`)

Если безоглядно доверять заголовку `X-Forwarded-For`, злоумышленник подставит `X-Forwarded-For: 127.0.0.1` и обойдёт лимиты. По умолчанию `ForwardedHeadersMiddleware` доверяет только loopback. В Kubernetes нужно явно указать доверенную подсеть Ingress:

```csharp
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    // Принимаем от прокси исходный IP клиента (X-Forwarded-For) и исходную схему http/https (X-Forwarded-Proto)
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;

    // Очищаем дефолтные списки loopback, чтобы явно контролировать список доверенных узлов
    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();

    // Доверяем строго подсети кластерного Ingress / внутренней сети K8s,
    // чтобы внешний клиент не мог подменить X-Forwarded-For напрямую
    options.KnownNetworks.Add(new IPNetwork(IPAddress.Parse("10.244.0.0"), 16));

    // Ограничиваем разбор одним хопом справа в цепочке X-Forwarded-For,
    // чтобы игнорировать поддельные IP, дописанные клиентом в начало заголовка
    options.ForwardLimit = 1;
});
```

Параметр `ForwardLimit` (по умолчанию `1`) ограничивает число хопов, которые Middleware читает справа в цепочке `X-Forwarded-For: fake_client, real_client, proxy`. Это защищает API от подмены IP в начале заголовка.

## 3. Как это выглядит в БД (пример строк)

Таблица `user_permissions` в PostgreSQL служит источником RBAC и генерирует события `LISTEN/NOTIFY` при отзыве прав сотрудника:

| subject_id | employee_name | branch_id | role | is_active | permissions_version | revoked_at |
| --- | --- | --- | --- | --- | --- | --- |
| `sub-1042` | Иванов Алексей | `MSK-01` | `DealManager` | `true` | `3` | `NULL` |
| `sub-1087` | Петрова Елена | `SPB-02` | `RiskOfficer` | `true` | `7` | `NULL` |
| `sub-0914` | Сидоров Дмитрий | `KZN-01` | `DealManager` | `false` | `4` | `2026-12-01 16:45Z` |

## 4. Код в проекте ProductsFlow

- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/KeycloakIdentityTokenExchange.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/KeycloakIdentityTokenExchange.cs): реализация Keycloak Token Exchange (RFC 8693) с кэшированием обменов и изоляцией аудитории.
- [`backend/libs/ProductsFlow.Security.Identity/Tokens/JwksAccessTokenVerifier.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Security.Identity/Tokens/JwksAccessTokenVerifier.cs): строгая проверка JWT-токенов по кэшированным ключам JWKS (`iss`, `aud`, `alg`, `exp`).
- [`backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/BffSessionCipher.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/BffSessionCipher.cs): шифрование пользовательских сессий BFF алгоритмом `AES-256-GCM` перед записью в Redis.
- [`backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Program.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/Program.cs): правильный порядок конвейера Middleware (`UseForwardedHeaders()` строго до `UseRateLimiter()` и аутентификации).
- [`backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Infrastructure/Profile/PostgresIdentityProfileInvalidationListener.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Identity/src/Infrastructure/ProductsFlow.Identity.Infrastructure/Profile/PostgresIdentityProfileInvalidationListener.cs): мгновенный сброс кэша прав сотрудника при отзыве доступа через PostgreSQL `LISTEN/NOTIFY`.

## 5. Развёрнутый рассказ для интервью (~5 минут)

> **1. Внешний периметр: BFF, OIDC PKCE и никаких JWT в браузере (~1 мин).**
> «Для браузерного кабинета мы используем паттерн **BFF (Backend for Frontend)** вместо хранения JWT в `localStorage`. Вход идёт через OIDC Authorization Code + PKCE (`S256`). Полученные от Keycloak access и refresh токены BFF шифрует алгоритмом `AES-256-GCM` (`BffSessionCipher.cs`) и сохраняет в Redis. Браузер получает только непрозрачную cookie `HttpOnly; Secure; SameSite=Lax` с защитой от CSRF. Даже при XSS злоумышленник не вытащит токены. При увольнении сотрудника или выходе удаление ключа в Redis мгновенно закрывает доступ».
>
> **2. Межсервисный периметр: Keycloak Token Exchange (RFC 8693) (~1 мин).**
> «Внутри кластера передавать один широкий JWT через всю цепочку (BFF, Deal API, Catalog API) небезопасно. Это открывает атаку **Confused Deputy**: при компрометации одного сервиса его токен подойдёт к другим. Поэтому на каждом хопе работает **Keycloak Token Exchange (RFC 8693)** (`KeycloakIdentityTokenExchange.cs`). Входящий токен обменивается на новый с узкой аудиторией (`aud = catalog-api`) и минимальным набором scope. Каждый целевой сервис проверяет подпись локально по кэшированным ключам JWKS (`JwksAccessTokenVerifier.cs`) и не дёргает Keycloak на каждую валидацию».
>
> **3. Производительность Token Exchange и отзыв прав (~1 мин).**
> «Если обменивать токен на каждый gRPC-вызов напрямую, Keycloak быстро ляжет по CPU. Чтобы этого избежать, мы кэшируем обменянные токены локально (Single-Flight по ключу `SHA-256(subject_token) + target_audience`) с TTL на 30-60 секунд меньше срока жизни токена. Для быстрого отзыва прав при увольнении или смене филиала менеджера мы чистим Redis-сессию и сбрасываем локальный кэш прав по подам через PostgreSQL `LISTEN/NOTIFY` (`PostgresIdentityProfileInvalidationListener.cs`)».
>
> **4. Порядок Middleware: `UseForwardedHeaders` строго до `UseRateLimiter` (~1 мин).**
> «В конвейере ASP.NET Core (`Storefront Program.cs`) частая ошибка в Kubernetes возникает, когда `UseRateLimiter()` ставят *раньше* `UseForwardedHeaders()`. Тогда Rate Limiter читает в `RemoteIpAddress` внутренний IP кластерного Ingress-контроллера (`10.244.0.1`) вместо реального IP клиента. Один бот выедает квоту, и API возвращает `429 Too Many Requests` всем пользователям (Self-Inflicted DoS). Поэтому `UseForwardedHeaders()` всегда идёт первым в пайплайне».
>
> **5. Защита от IP-спуфинга и ресурсная авторизация (~1 мин).**
> «Просто включить `UseForwardedHeaders()` недостаточно, потому что злоумышленник может прислать поддельный `X-Forwarded-For: 127.0.0.1`. Мы явно очищаем `KnownNetworks` и `KnownProxies`, добавляем только доверенную подсеть Ingress и фиксируем `ForwardLimit = 1`, чтобы читать ровно один хоп справа. Наконец, валидный токен подтверждает только *аутентификацию*. Право на конкретную сделку (`DealId` и филиал) всегда проверяет целевой сервис для защиты от BOLA/IDOR».

## 6. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `Token Exchange` | «В чём отличие Token Exchange (delegation/impersonation) от обычного Client Credentials?» | Client Credentials теряет контекст конечного пользователя (`sub`). Token Exchange сохраняет субъект пользователя для аудита и BOLA-проверок, одновременно сужая `audience` и `scope` под целевой сервис. |
| `ForwardedHeaders` | «Что произойдёт, если перед кластером стоит CDN (Cloudflare) + AWS ALB + Nginx Ingress (3 прокси)?» | Нужно настроить `ForwardLimit = 3` и добавить все доверенные диапазоны прокси в `KnownNetworks`. Альтернатива: читать проверенный CDN-заголовок (например, `CF-Connecting-IP`) строго с проверкой источника. |
| `Keycloak` недоступен | «Если Keycloak лёг на 5 минут, встанет ли весь сервис?» | Уже аутентифицированные запросы продолжают проверяться по кэшированным JWKS-ключам (`JwksAccessTokenVerifier`) и кэшу обменов до истечения TTL. Временно деградируют только новые логины и refresh. |
| `AuthN` vs `AuthZ` | «Почему нельзя зашить все бизнес-права на конкретные договоры прямо внутрь JWT?» | JWT раздуется до десятков килобайт (превысит лимит HTTP-заголовков 8 КБ) и устареет сразу после смены прав до истечения `exp`. В JWT кладём `sub` и базовые роли, а права на ресурсы проверяет владелец данных. |
| `CSRF` в BFF | «Достаточно ли одного `SameSite=Lax` для защиты BFF от CSRF?» | `SameSite=Lax` закрывает большинство атак. Для защиты от старых браузеров и атак с соседних поддоменов добавляем Antiforgery-токен или проверку кастомного заголовка (`X-CSRF: 1`), который браузер не отправляет без CORS preflight. |
