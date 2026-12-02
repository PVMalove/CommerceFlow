# Безопасность и периметр API: Keycloak Token Exchange (RFC 8693) и порядок Middleware

Конспект по защите внешнего и внутреннего периметра микросервисов на ASP.NET Core: обмен токенов по спецификации RFC 8693, изоляция Web-сессий через BFF и Redis (`AES-256-GCM`), порядок `UseForwardedHeaders` строго до `UseRateLimiter` и защита от DDoS / IP-спуфинга.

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
- **Разделение AuthN и AuthZ:** валидный JWT подтверждает подлинность субъекта (AuthN), а проверку прав на конкретный `DealId` выполняет целевой сервис.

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

**Суть.** В продакшене перед ASP.NET Core (Kestrel) всегда стоит прокси, балансировщик, Cloudflare или Ingress-контроллер Kubernetes. Прямое TCP-соединение к Kestrel устанавливает именно прокси, поэтому `HttpContext.Connection.RemoteIpAddress` равен внутреннему IP прокси (например, `10.244.0.1`), а реальный IP клиента передаётся в заголовке `X-Forwarded-For`. **`UseForwardedHeaders()` обязан стоять строго до `UseRateLimiter()`**, иначе лимитер будет считать квоту по IP прокси.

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

## Краткий пересказ-ответ для интервью

> «На внешнем периметре Web-клиент ходит через **BFF**: авторизация идёт по OIDC Authorization Code + PKCE, сессия шифруется `AES-256-GCM` в Redis, а браузер получает только `HttpOnly; Secure; SameSite=Lax` cookie — JWT вообще не попадает в JavaScript. Внутри кластера между сервисами работает **Keycloak Token Exchange (RFC 8693)**: на каждом хопе входящий токен обменивается на новый с узкой аудиторией (`aud = catalog-service`), что закрывает атаку Confused Deputy; чтобы не положить Keycloak, обмены кэшируются через Single-Flight по `SHA-256(token)+aud`, а при увольнении права сбрасываются через Redis + PostgreSQL `LISTEN/NOTIFY`. В конвейере ASP.NET Core **`UseForwardedHeaders()` обязан стоять строго до `UseRateLimiter()`**, иначе за Ingress все клиенты делят один IP прокси и один спамер вызовет `429` для всех; от IP-спуфинга защищают явно заданные `KnownNetworks` и `ForwardLimit = 1`».
