# Безопасность, криптография и OWASP API Top-10 в .NET

Конспект уровня **Senior** по прикладной безопасности бэкенда на .NET: современная криптография (`AES-256-GCM`, `HMAC-SHA256` и `FixedTimeEquals` (сравнение за постоянное время: `FixedTime` указывает на защиту от timing-атак по времени ответа), `RS256`, `ES256`, `Argon2id`), защита JWT и JWKS от реальных атак, противодействие OWASP API Top-10 (`BOLA/IDOR`, Mass Assignment, SSRF, CSRF, XSS) и безопасная работа с cookie и секретами.

## 1. Практическая криптография в .NET: что для чего

| Задача | Правильный примитив | Чего НЕЛЬЗЯ использовать |
| --- | --- | --- |
| Шифрование сессий и данных в Redis или БД | **AEAD: `AES-256-GCM`** (`System.Security.Cryptography.AesGcm`): шифрование, тег целостности и уникальный случайный 12-байтный `nonce` на каждую запись | `AES-ECB` (утекают паттерны), `AES-CBC` без HMAC (уязвим к Padding Oracle), повторное использование одного `nonce` в GCM (полный взлом ключа). |
| Подпись вебхуков и отпечатков `Idempotency-Key` | **`HMAC-SHA256`** и сравнение через **`CryptographicOperations.FixedTimeEquals`** | Обычное `==` или `SequenceEqual` (уязвимо к Timing Attack по времени сравнения байтов). |
| Асимметричная подпись JWT и токенов | **`RS256`** или **`ES256`** (приватный ключ только у IdP/Keycloak, публичные ключи раздаются по **JWKS**) | Симметричный `HS256` на десятки микросервисов (компрометация любого сервиса позволяет подделывать токены для всех). |
| Хранение паролей пользователей | **`Argon2id`**, `PBKDF2-SHA512` (600k+ итераций) или `bcrypt` с уникальной солью на пароль | Голый `SHA-256` или `MD5` (ломается на GPU за секунды). |
| Генерация токенов, `nonce`, `state`, `PKCE` | **`RandomNumberGenerator.GetBytes(...)`** (CSPRNG) | `System.Random` или `Guid.NewGuid()` (предсказуемы). |

## 2. Атаки на JWT и обязательный чеклист валидации

В атаках **`alg: none`** и **Algorithm Confusion** (подмена `RS256` на `HS256`) злоумышленник меняет заголовок JWT на `HS256` и подписывает токен известным публичным ключом сервера. Чтобы закрыть вектор, сервис задаёт жёсткий белый список алгоритмов (`ValidAlgorithms`) и никогда не доверяет полю `alg` из входящего токена.

Ниже показана базовая конфигурация `TokenValidationParameters` в ASP.NET Core:

```csharp
var validationParameters = new TokenValidationParameters
{
    // Фиксируем белый список алгоритмов (защита от alg: none и подмены RS256 на HS256).
    ValidAlgorithms = [SecurityAlgorithms.RsaSha256],

    // Обязательно требуем подпись и время истечения токена.
    RequireSignedTokens = true,
    RequireExpirationTime = true,

    // Проверяем издателя и целевой сервис (защита от Confused Deputy,
    // когда токен сервиса A приносят в сервис B).
    ValidateIssuer = true,
    ValidIssuer = "https://auth.productsflow.local/realms/main",
    ValidateAudience = true,
    ValidAudience = "order-api",

    // Сжимаем допуск рассинхронизации часов с дефолтных 5 минут до 30 секунд.
    ValidateLifetime = true,
    ClockSkew = TimeSpan.FromSeconds(30)
};
```

Дополнительно ограничивайте максимальный размер токена (`MaximumTokenSizeInBytes`, например 8 КБ) против DoS-атак на парсер заголовков и кэшируйте JWKS с rate-limit на обновление ключей при получении неизвестного `kid`, чтобы злоумышленник не устроил шторм запросов к IdP.

## 3. OWASP API Security Top-10 на практике

| Уязвимость | Как атакуют | Как защищаемся в .NET / ProductsFlow |
| --- | --- | --- |
| **API1: BOLA / IDOR** (номер 1 в проде) | Пользователь A меняет `GET /orders/101` на `GET /orders/102` чужого клиента. | **Ресурсная авторизация на каждый запрос:** фильтр `WHERE id = @orderId AND customer_id = @currentUserId` (или Policy Handler). Токен подтверждает *кто ты*, но не даёт право на чужой `OrderId`. |
| **API3: Mass Assignment** | Передача лишнего JSON-поля `"role": "Admin"` или `"price": 1` прямо в EF-сущность. | Никогда не биндите HTTP-запрос напрямую в доменную или EF-сущность. Принимайте только узкие DTO или Command-записи. |
| **API4: Unrestricted Resource Consumption** | Отправка 50 МБ JSON или `pageSize=1000000` для OOM и DoS. | `MaxRequestBodySize`, ограничение `pageSize <= 100`, Rate Limiter, Bulkhead и жёсткие таймауты. |
| **API7: SSRF** | Пользователь передаёт URL аватара или вебхука `http://169.254.169.254/latest/meta-data/` (облачные метаданные). | Запрет приватных и link-local IP после DNS-резолва, белый список доменов, отключение редиректов для исходящих вебхуков. |
| **XSS + CSRF (в браузере)** | Кража токена из `localStorage` скриптом или подделка POST-запроса с чужого сайта. | Паттерн **BFF**: JWT никогда не попадает в браузер. Cookie ставится с префиксом **`__Host-`** и атрибутами `HttpOnly`, `Secure`, `SameSite=Lax`, `Path=/`, плюс Antiforgery или кастомный заголовок `X-CSRF: 1`. |

```sql
-- Ресурсная авторизация против BOLA/IDOR прямо в SQL-запросе:
-- даже если злоумышленник узнал чужой @order_id, БД вернёт 0 строк,
-- потому что @current_user_id взят из проверенного claim sub токена, а не из тела запроса.
SELECT id, status, total_amount, created_at
FROM orders
WHERE id = @order_id
  AND customer_id = @current_user_id;
```

> **Главная ошибка:** ограничиваться атрибутом `[Authorize]` и заменой `int` на `Guid` в URL, считая, что `Guid` защитит от BOLA/IDOR. Валидный JWT подтверждает только личность пользователя, а `Guid` утекает через логи, заголовки `Referer` и историю браузера. Каждый обработчик обязан проверять владение ресурсом на сервере (по `customer_id` из проверенного токена), а не доверять идентификатору из маршрута.

## 4. Управление секретами и ротация ключей

Команда не хранит секреты в Git, инструкциях `ENV` внутри Dockerfile или логах. В Kubernetes секреты доставляют через External Secrets Operator, HashiCorp Vault или CSI Secrets Store в виде монтируемых файлов или защищённых переменных окружения.

Для **ротации ключей без даунтайма (Key Ring и `kid`)** шифротекст сессии в Redis хранит идентификатор ключа (например `kid: v2`). При ротации сервис шифрует новые записи новым ключом `v3`, а старый `v2` остаётся в кольце для расшифровки до истечения TTL сессий, после чего удаляется.

## 5. Как это выглядит в БД (пример строк)

Таблица `security_audit_events` в PostgreSQL фиксирует аудит критичных событий безопасности и попыток нарушений BOLA и JWT без сохранения сырых токенов:

| event_id | event_type | actor_sub | target_resource | outcome | key_id | created_at |
| --- | --- | --- | --- | --- | --- | --- |
| `sec-801` | `TokenExchange` | `usr-1042` | `aud:catalog-api` | `Allowed` | `kc-rsa-2026-04` | `2026-04-02 10:11:02Z` |
| `sec-802` | `OrderAccess` | `usr-1087` | `order:7c1a…01` | `DeniedBola` | `kc-rsa-2026-04` | `2026-04-02 10:11:18Z` |
| `sec-803` | `SessionDecrypt` | `sid-9a2f` | `bff-session` | `RotatedKeyOk` | `bff-aes-v3` | `2026-04-02 10:12:00Z` |

## 6. Код в проекте ProductsFlow

- [`backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/BffSessionCipher.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/BffSessionCipher.cs): шифрование сессий Storefront BFF с аутентифицированным шифрованием (`AES-GCM`) перед сохранением в Redis.
- [`backend/libs/ProductsFlow.Security.Identity/Tokens/JwksAccessTokenVerifier.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Security.Identity/Tokens/JwksAccessTokenVerifier.cs): локальная валидация JWT по кэшированным JWKS-ключам со строгой проверкой подписи, `iss`, `aud` и алгоритма.
- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/KeycloakIdentityTokenExchange.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/KeycloakIdentityTokenExchange.cs): межсервисный обмен токенов RFC 8693 для сужения `audience` (защита от Confused Deputy).
- [`backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowWebHardeningExtensions.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowWebHardeningExtensions.cs): жёсткие лимиты тела запросов и защитные HTTP-заголовки на периметре.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. Прикладная криптография без самодеятельности (~1 мин).**
> «В безопасности действует простое правило: не изобретать собственную криптографию и выбирать стандартный примитив под каждую задачу. Для шифрования данных и сессий (как в нашем `BffSessionCipher.cs` перед записью в Redis) мы применяем аутентифицированное шифрование `AES-256-GCM` со свежим криптостойким `nonce` из `RandomNumberGenerator` на каждую операцию. Оно даёт одновременно конфиденциальность и защиту от подмены байтов. Для подписи вебхуков или отпечатков `Idempotency-Key` (ключ идемпотентности: защищает от дублей при ретраях, а суффикс `_v2` в `fingerprint_v2` позволяет бесшовно мигрировать алгоритм хеширования) используем `HMAC-SHA256` и сравниваем теги через `CryptographicOperations.FixedTimeEquals` для защиты от timing-атак. Пароли хешируем только медленными функциями вроде `Argon2id` с солью, но никогда голым SHA-256».
>
> **2. Безопасность браузерной сессии и паттерн BFF (~1 мин).**
> «Мы не отдаём access и refresh JWT в JavaScript и `localStorage`, потому что любая XSS-уязвимость в сторонней библиотеке мгновенно украдёт токены. Вместо этого Storefront работает как BFF: авторизация проходит по OIDC Authorization Code и PKCE (`S256`), токены шифруются через `BffSessionCipher` (шифратор сессий BFF: слово `Cipher`, в отличие от `Hasher`, означает обратимое шифрование в обе стороны через `AES-256-GCM`) и хранятся в Redis. Браузер получает только непрозрачную cookie с префиксом `__Host-`, флагами `HttpOnly`, `Secure`, `SameSite=Lax` и защитой от CSRF».
>
> **3. JWT, JWKS и защита межсервисного периметра (~1 мин).**
> «Внутри кластера сервисы общаются по асимметрично подписанным JWT (`RS256` или `ES256`) и проверяют их локально по кэшированным ключам JWKS (`JwksAccessTokenVerifier.cs`). В валидации мы фиксируем белый список алгоритмов (защита от `alg: none` и подмены на `HS256`), строго проверяем `iss`, `aud` и `exp` с минимальным `ClockSkew` и ограничиваем размер токена. Чтобы закрыть атаку Confused Deputy, когда токен одного сервиса пытаются предъявить другому, мы используем Keycloak Token Exchange (RFC 8693, `KeycloakIdentityTokenExchange.cs`) и сужаем `audience` под конкретного получателя».
>
> **4. OWASP API Top-10 в ежедневном коде (~1 мин).**
> «Среди реальных уязвимостей бэкенда на первом месте стоит BOLA/IDOR. Валидный JWT доказывает только аутентификацию, поэтому право доступа к конкретному `OrderId` мы проверяем на уровне сервиса и SQL-запроса по `customer_id` и правам. От Mass Assignment защищают узкие DTO вместо биндинга в EF-сущности. От DoS спасают лимиты тела запроса, ограничение `pageSize` и Rate Limiting (`ProductsFlowWebHardeningExtensions.cs`). Для исходящих вебхуков мы защищаемся от SSRF: блокируем приватные диапазоны IP и облачный адрес метаданных `169.254.169.254`».
>
> **5. Ротация секретов и аудит (~1 мин).**
> «Секреты никогда не попадают в репозиторий и логи. В ключи шифрования и подписи сразу закладывается `kid` (идентификатор ключа), чтобы их можно было плавно ротировать без разлогина всех пользователей. Отказы по правам и проверке подписи пишутся в аудит-лог без самих секретных значений».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `AES-256-GCM` | «Что произойдёт, если дважды зашифровать разные сообщения одним ключом и одинаковым `nonce` в GCM?» | Произойдёт полный взлом. XOR шифротекстов раскрывает XOR открытых текстов и позволяет восстановить ключ аутентификации GHASH для подделки любых сообщений. Поэтому `nonce` всегда берут из `RandomNumberGenerator`, а ключ ротируют задолго до лимита записей. |
| `FixedTimeEquals` | «Как именно работает Timing Attack на сравнение HMAC?» | Обычное побайтовое сравнение завершается на первом несовпадающем байте. Замеряя микросекунды ответа на тысячах запросов, атакующий подбирает HMAC по одному байту за раз. `FixedTimeEquals` всегда проходит все 32 байта за константное время. |
| `__Host-` cookie | «Зачем нужен префикс `__Host-` у cookie?» | Браузер жёстко требует, чтобы такая cookie имела `Secure`, `Path=/` и **не имела** атрибута `Domain`. Это защищает от подмены cookie со скомпрометированного поддомена (Session Fixation). |
| `BOLA` / `IDOR` | «Достаточно ли использовать `Guid` вместо `int` в URL, чтобы защититься от BOLA?» | Нет. `Guid` даёт только security by obscurity: защищает от простого перебора, но не спасает при утечке URL в логах, `Referer` или истории. Надёжная защита всегда проверяет владение ресурсом на сервере. |
| `PKCE` | «Зачем нужен PKCE (`code_verifier` / `code_challenge`), если у BFF уже есть `client_secret`?» | PKCE защищает от перехвата `authorization_code`, а также от атак CSRF и code injection на шаге редиректа. Спецификация OAuth 2.1 делает PKCE обязательным для всех клиентов, включая confidential BFF. |
