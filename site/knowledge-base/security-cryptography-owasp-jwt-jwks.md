# Безопасность, криптография и OWASP API Top-10 в .NET

Конспект уровня **Senior** по прикладной безопасности бэкенда на .NET: современная криптография (`AES-256-GCM`, `HMAC-SHA256` + `FixedTimeEquals` (сравнение за постоянное время — FixedTime прямо указывает на защиту от timing-атак по времени ответа), `RS256`/`ES256`, `Argon2id`), защита JWT/JWKS от реальных атак, противодействие OWASP API Top-10 (`BOLA/IDOR`, Mass Assignment, SSRF, CSRF, XSS) и безопасная работа с cookie и секретами.

## 1. Практическая криптография в .NET: что для чего

| Задача | Правильный примитив | Чего НЕЛЬЗЯ использовать |
| --- | --- | --- |
| Шифрование сессий/данных в Redis или БД | **AEAD: `AES-256-GCM`** (`System.Security.Cryptography.AesGcm`) — шифрование + тег целостности + уникальный случайный 12-байтный `nonce` на каждую запись | `AES-ECB` (утекают паттерны), `AES-CBC` без HMAC (уязвим к Padding Oracle), повторное использование одного `nonce` в GCM (полный взлом ключа!). |
| Подпись вебхуков / `Idempotency-Key` отпечатков | **`HMAC-SHA256`** + сравнение через **`CryptographicOperations.FixedTimeEquals`** | Обычное `==` / `SequenceEqual` (уязвимо к Timing Attack по времени сравнения байтов). |
| Асимметричная подпись JWT / токенов | **`RS256`** или **`ES256`** (приватный ключ только у IdP/Keycloak, публичные ключи раздаются по **JWKS**) | Симметричный `HS256` на десятки микросервисов (компрометация любого сервиса позволяет подделывать токены для всех!). |
| Хранение паролей пользователей | **`Argon2id`** / `PBKDF2-SHA512` (600k+ итераций) / `bcrypt` с уникальной солью на пароль | Голый `SHA-256` / `MD5` (ломается на GPU за секунды). |
| Генерация токенов, `nonce`, `state`, `PKCE` | **`RandomNumberGenerator.GetBytes(...)`** (CSPRNG) | `System.Random` / `Guid.NewGuid()` (предсказуемы!). |

## 2. Атаки на JWT и обязательный чеклист валидации

- **Атака `alg: none` и Algorithm Confusion (`RS256 → HS256`):** злоумышленник меняет заголовок JWT на `HS256` и подписывает токен публичным ключом сервера. **Защита:** жёсткий белый список разрешённых алгоритмов (`ValidAlgorithms = [SecurityAlgorithms.RsaSha256]`), никогда не доверять полю `alg` из токена вслепую.
- **Чеклист валидации в .NET (`TokenValidationParameters`):**
  - `ValidateIssuer = true`, `ValidateAudience = true` (защита от **Confused Deputy**, когда токен от сервиса A несут в сервис B!).
  - `ValidateLifetime = true`, `ClockSkew = TimeSpan.FromSeconds(30)` (не дефолтные 5 минут!).
  - `RequireSignedTokens = true`, `RequireExpirationTime = true`.
  - Ограничение размера токена (`MaximumTokenSizeInBytes`, например 8 КБ) против DoS парсера гигантскими заголовками.
  - Кэширование JWKS с защитой от шторма запросов к IdP при неизвестном `kid` (rate-limit на refresh ключей).

## 3. OWASP API Security Top-10 на практике

| Уязвимость | Как атакуют | Как защищаемся в .NET / ProductsFlow |
| --- | --- | --- |
| **API1: BOLA / IDOR** (№1 в проде!) | Пользователь A меняет `GET /orders/101` на `GET /orders/102` чужого клиента. | **Ресурсная авторизация на каждый запрос:** `WHERE id = @orderId AND customer_id = @currentUserId` (или Policy Handler). Токен подтверждает *кто ты*, но не право на чужой `OrderId`! |
| **API3: Mass Assignment** | Передача лишнего JSON-поля `"role": "Admin"` или `"price": 1` прямо в EF-сущность. | Никогда не биндить HTTP-запрос напрямую в доменную/EF-сущность — только явные узкие DTO/Command-записи. |
| **API4: Unrestricted Resource Consumption** | Отправка 50 МБ JSON или `pageSize=1000000` для OOM/DoS. | `MaxRequestBodySize`, ограничение `pageSize <= 100`, Rate Limiter, Bulkhead, жёсткие таймауты. |
| **API7: SSRF** | Пользователь передаёт URL аватара/вебхука `http://169.254.169.254/latest/meta-data/` (облачные метаданные!). | Запрет приватных/link-local IP после DNS-резолва, белый список доменов, отключение редиректов для исходящих вебхуков. |
| **XSS + CSRF (в браузере)** | Кража токена из `localStorage` скриптом или подделка POST-запроса с чужого сайта. | Паттерн **BFF**: JWT никогда не попадает в браузер; cookie с префиксом **`__Host-`** + `HttpOnly; Secure; SameSite=Lax; Path=/` + Antiforgery/кастомный заголовок `X-CSRF: 1`. |

## 4. Управление секретами и ротация ключей

- **Никаких секретов в Git, Dockerfile `ENV` или логах.** В Kubernetes — External Secrets Operator / HashiCorp Vault / CSI Secrets Store, передаваемые как монтируемые файлы или защищённые Env.
- **Ротация ключей без даунтайма (Key Ring / `kid`):** шифротекст сессии в Redis хранит идентификатор ключа (`kid: v2`). При ротации новый ключ `v3` используется для шифрования новых записей, а старый `v2` остаётся в кольце для расшифровки до истечения TTL сессий, после чего удаляется.

## 5. Как это выглядит в БД (пример строк)

Таблица `security_audit_events` (PostgreSQL — аудит критичных событий безопасности и попыток нарушений BOLA/JWT без сохранения сырых токенов):

| event_id | event_type | actor_sub | target_resource | outcome | key_id | created_at |
| --- | --- | --- | --- | --- | --- | --- |
| `sec-801` | `TokenExchange` | `usr-1042` | `aud:catalog-api` | `Allowed` | `kc-rsa-2026-04` | `2026-04-02 10:11:02Z` |
| `sec-802` | `OrderAccess` | `usr-1087` | `order:7c1a…01` | `DeniedBola` | `kc-rsa-2026-04` | `2026-04-02 10:11:18Z` |
| `sec-803` | `SessionDecrypt` | `sid-9a2f` | `bff-session` | `RotatedKeyOk` | `bff-aes-v3` | `2026-04-02 10:12:00Z` |

## 6. Код в проекте ProductsFlow

- [`backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/BffSessionCipher.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/BffSessionCipher.cs) — шифрование сессий Storefront BFF с аутентифицированным шифрованием (`AES-GCM`) перед сохранением в Redis.
- [`backend/libs/ProductsFlow.Security.Identity/Tokens/JwksAccessTokenVerifier.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Security.Identity/Tokens/JwksAccessTokenVerifier.cs) — локальная валидация JWT по кэшированным JWKS-ключам со строгой проверкой подписи, `iss`, `aud` и алгоритма.
- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/KeycloakIdentityTokenExchange.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/KeycloakIdentityTokenExchange.cs) — межсервисный обмен токенов RFC 8693 для сужения `audience` (защита от Confused Deputy).
- [`backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowWebHardeningExtensions.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowWebHardeningExtensions.cs) — жёсткие лимиты тела запросов и защитные HTTP-заголовки на периметре.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. Прикладная криптография без самодеятельности (~1 мин).**
> «В безопасности главное правило — не изобретать собственную криптографию и выбирать правильный стандартный примитив под задачу. Для шифрования данных в покое и сессий (как в нашем `BffSessionCipher.cs` перед записью в Redis) используем аутентифицированное шифрование `AES-256-GCM` со свежим криптостойким `nonce` из `RandomNumberGenerator` на каждую операцию — оно гарантирует и конфиденциальность, и защиту от подмены байтов. Для проверки подписи вебхуков или отпечатков `Idempotency-Key` (ключ идемпотентности — защищает от дублей при ретраях; суффикс _v2 в fingerprint_v2 позволяет бесшовно мигрировать алгоритм хеширования) используем `HMAC-SHA256` и обязательно сравниваем теги через `CryptographicOperations.FixedTimeEquals`, чтобы исключить timing-атаки. Для паролей — только медленные функции вроде `Argon2id` с солью, никогда голый SHA-256».
>
> **2. Безопасность браузерной сессии и паттерн BFF (~1 мин).**
> «Для веб-клиентов мы принципиально не отдаём access и refresh JWT в JavaScript и `localStorage`, потому что любая XSS-уязвимость в сторонней библиотеке мгновенно сольёт токены. Вместо этого Storefront работает как BFF: авторизация идёт по OIDC Authorization Code + PKCE (`S256`), сами токены шифруются через `BffSessionCipher` (шифратор сессий BFF — слово Cipher (в отличие от Hasher) означает обратимое шифрование в обе стороны (AES-256-GCM)) и кладутся в Redis, а браузер получает только непрозрачную cookie с флагами `HttpOnly; Secure; SameSite=Lax` (и префиксом `__Host-`) плюс защиту от CSRF».
>
> **3. JWT, JWKS и защита межсервисного периметра (~1 мин).**
> «Внутри кластера сервисы общаются с асимметрично подписанными JWT (`RS256`/`ES256`) и проверяют их локально по кэшированным ключам JWKS (`JwksAccessTokenVerifier.cs`). В валидации обязательно фиксируем белый список алгоритмов (защита от `alg: none` и подмены на `HS256`), строго проверяем `iss`, `aud`, `exp` с минимальным `ClockSkew` и ограничиваем максимальный размер токена. А чтобы избежать атаки Confused Deputy — когда токен одного сервиса переиспользуют для вызова другого — применяем Keycloak Token Exchange (RFC 8693, `KeycloakIdentityTokenExchange.cs`), сужая `audience` под конкретного получателя».
>
> **4. OWASP API Top-10 в ежедневном коде (~1 мин).**
> «Если говорить про реальные дыры в бэкендах, то на первом месте с огромным отрывом — BOLA/IDOR: валидный JWT доказывает только аутентификацию, но право доступа к конкретному `OrderId` мы обязаны проверять прямо на уровне сервиса и SQL-запроса по `customer_id`/правам. От Mass Assignment защищают отдельные узкие DTO вместо биндинга в EF-сущности; от DoS — лимиты тела запроса, `pageSize` и Rate Limiting (`ProductsFlowWebHardeningExtensions.cs`); а при работе с внешними URL вебхуков защищаемся от SSRF, блокируя приватные диапазоны IP и облачный адрес метаданных `169.254.169.254`».
>
> **5. Ротация секретов и аудит (~1 мин).**
> «Секреты никогда не коммитятся в репозиторий и не печатаются в логи. Для ключей шифрования и подписи сразу закладываем `kid` (идентификатор ключа), чтобы их можно было плавно ротировать без выкидывания всех пользователей из сессий, а попытки отказа по правам или подписи фиксируем в аудит-логе без самих секретных значений».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `AES-256-GCM` | «Что произойдёт, если дважды зашифровать разные сообщения одним ключом и одинаковым `nonce` в GCM?» | Катастрофа: XOR шифротекстов раскрывает XOR открытых текстов и позволяет восстановить ключ аутентификации GHASH (подделка любых сообщений). Поэтому `nonce` всегда генерируется из `RandomNumberGenerator` и ключ ротируется задолго до лимита записей. |
| `FixedTimeEquals` | «Как именно работает Timing Attack на сравнение HMAC?» | Обычное побайтовое сравнение выходит на первом несовпадающем байте: замеряя микросекунды ответа на тысячах запросов, атакующий подбирает HMAC по одному байту за раз. `FixedTimeEquals` всегда проходит все 32 байта за константное время. |
| `__Host-` cookie | «Зачем нужен префикс `__Host-` у cookie?» | Браузер жёстко требует, чтобы cookie с таким именем имела `Secure`, `Path=/` и **не имела** атрибута `Domain` — это защищает от подмены cookie скомпрометированным поддоменом (Session Fixation). |
| `BOLA` / `IDOR` | «Достаточно ли использовать `Guid` вместо `int` в URL, чтобы защититься от BOLA?» | Нет! `Guid` — это security by obscurity (защищает только от простого перебора, но не от утечки URL в логах/Referer/истории). Настоящая защита — всегда проверка владения ресурсом на сервере. |
| `PKCE` | «Зачем нужен PKCE (`code_verifier` / `code_challenge`), если у BFF уже есть `client_secret`?» | Защищает от перехвата `authorization_code` и атак CSRF/code injection на шаге редиректа (OAuth 2.1 делает PKCE обязательным для всех клиентов, включая confidential BFF). |
