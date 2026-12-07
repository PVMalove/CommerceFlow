# HTTP, REST, JSON, валидация и базовые схемы аутентификации

Базовый конспект уровня **Junior и Middle** по веб-разработке на ASP.NET Core. Внутри разобраны анатомия HTTP-запроса и ответа, семантика методов и статус-кодов, идемпотентность REST, работа CORS и кэш-заголовков, сериализация через `System.Text.Json`, валидация `FluentValidation` и сравнение Cookies с JWT.

## 1. HTTP-методы: безопасность (Safe) и идемпотентность

| Метод | Безопасный (не меняет состояние)? | Идемпотентный (N вызовов = 1 вызов)? | Типичный пример в REST API |
| --- | --- | --- | --- |
| `GET` | Да | Да | Получить карточку заказа `GET /api/v1/orders/{id}` |
| `HEAD` | Да | Да | Проверить `ETag` или `Content-Length` без тела ответа |
| `PUT` | Нет | **Да** | Полная замена ресурса или upsert по известному ID |
| `DELETE` | Нет | **Да** | Удаление ресурса (повторный вызов не меняет итог) |
| `POST` | Нет | **Нет** (без `Idempotency-Key`) | Создание заказа, запуск checkout |
| `PATCH` | Нет | Зависит от операции | Частичное обновление полей (JSON Merge Patch или JSON Patch) |

Основные статус-коды HTTP:

- Успех (`2xx`): `200 OK`, `201 Created` (с заголовком `Location`), `202 Accepted` (асинхронная задача принята, например сага), `204 No Content`.
- Кэширование (`3xx`): `304 Not Modified`, когда клиент прислал `If-None-Match` с совпадающим `ETag` (тег версии ресурса HTTP, позволяющий клиенту слать `If-None-Match` и получать лёгкий `304 Not Modified` без повторной передачи JSON).
- Ошибки клиента (`4xx`): `400 Bad Request` (битый JSON или синтаксис), `401 Unauthorized` (нет или истёк токен аутентификации), `403 Forbidden` (пользователь известен, но прав на ресурс нет), `404 Not Found`, `409 Conflict` (версия устарела или дубль), `422 Unprocessable Entity` (валидный JSON, но нарушены бизнес-правила), `429 Too Many Requests` с заголовком `Retry-After` (стандартный HTTP-заголовок задержки перед повтором, сообщающий клиенту точное окно ожидания при `429 Too Many Requests`).
- Ошибки сервера (`5xx`): `500 Internal Server Error`, `502 Bad Gateway`, `503 Service Unavailable`, `504 Gateway Timeout`.

## 2. CORS, кэширование (`ETag` / `Cache-Control`) и `ProblemDetails`

- **CORS (Cross-Origin Resource Sharing)** ограничивает запросы в **браузере**, а не защищает сервер от скриптов (`curl` и Postman игнорируют CORS). При запросах с другого Origin (схема, хост, порт) с кастомными заголовками или `Content-Type: application/json` браузер сначала отправляет preflight-запрос `OPTIONS`. Стандарт запрещает сочетать `AllowAnyOrigin()` с `AllowCredentials()` ради безопасности cookie.
- Для HTTP-кэширования публичных каталогов сервер выставляет `Cache-Control: public, max-age=60, stale-while-revalidate=30`, а для персональных и платёжных данных указывает `Cache-Control: private, no-store`.
- По связке `ETag: "v42"` и `If-None-Match: "v42"` сервер возвращает `304 Not Modified` без тела ответа. Заголовок `If-Match` используют для оптимистической конкуренции (Optimistic Concurrency) в REST.
- Стандарт **RFC 9457 (`ProblemDetails`)** (единый стандарт ответа об ошибке по RFC 9457: машиночитаемый JSON вместо произвольных строк) задаёт структуру ошибок с полями `type`, `title`, `status`, `detail`, `traceId` и `errors`. Фронтенд и мобильные клиенты парсят такой ответ единообразно и не получают наружу сырые stack trace.

## 3. `System.Text.Json` и `FluentValidation`

```csharp
// Кэшируем JsonSerializerOptions как static readonly синглтон:
// создание нового экземпляра на каждый запрос заново строит кэш метаданных и грузит CPU.
public static class ApiJsonOptions
{
    public static readonly JsonSerializerOptions Default = new()
    {
        // Фиксируем единый стиль имён JSON для всех клиентов.
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        // Подключаем Source Generation для работы без рефлексии и быстрой сериализации.
        TypeInfoResolver = OrderJsonContext.Default
    };
}

// Деньги передаём только как decimal (или минорные единицы long), но не double/float.
public sealed record CreateOrderRequest(Guid CustomerId, decimal TotalAmount, string Currency);

// Source Generator компилирует сериализатор на этапе сборки (готово к Native AOT).
[JsonSerializable(typeof(CreateOrderRequest))]
public partial class OrderJsonContext : JsonSerializerContext;
```

- Библиотека `System.Text.Json` встроена в .NET и предпочтительнее `Newtonsoft.Json`. Она парсит UTF-8 напрямую поверх `ReadOnlySpan<byte>` (срез памяти только для чтения без копирования: `Span` означает «окно» поверх существующего буфера без новых аллокаций в куче) и `Utf8JsonReader` без промежуточных строк UTF-16, аллоцирует в разы меньше памяти и поддерживает Source Generation (`[JsonSerializable]`) для AOT и быстрого старта.
- Всегда держите единую политику `JsonNamingPolicy.CamelCase` и кэшируйте `JsonSerializerOptions` как синглтон. Денежные суммы передавайте как `decimal` или целые минорные единицы (`long`), но никогда как `double` или `float`.
- Библиотека `FluentValidation` отделяет правила проверки DTO и команд от самих моделей. Валидаторы легко покрывать юнит-тестами, а некорректный ввод отсекается до доменного слоя.

## 4. Аутентификация: Session Cookie vs JWT

| Критерий | Session Cookie (BFF + Redis) | Stateless JWT (Bearer Token) |
| --- | --- | --- |
| Где хранится в браузере | Cookie `HttpOnly; Secure; SameSite=Lax` (недоступна для JS) | В памяти SPA (в `localStorage` уязвима к XSS) |
| Мгновенный отзыв (Logout или бан) | **Да**: удаляем ключ в Redis, и доступ закрывается сразу | **Нет** без чёрного списка: токен действует до истечения `exp` |
| Защита от атак | Нужна защита от CSRF (`SameSite` и Antiforgery) | Не подвержена CSRF, но чувствительна к XSS и утечке токена |
| Где лучше применять | Браузерные приложения через BFF (`Storefront`) | Межсервисное взаимодействие (gRPC и HTTP), мобильные клиенты |

Токен JWT состоит из трёх частей `Header.Payload.Signature` в кодировке Base64Url. Блок `Payload` не зашифрован, а лишь закодирован в Base64 и защищён от подделки криптографической подписью (`RS256` или `ES256`), поэтому пароли и секреты внутри JWT не хранят.

> **Главная ошибка:** класть access и refresh JWT в `localStorage` браузера или хранить секретные данные в `Payload` токена. Любая XSS-уязвимость прочитает `localStorage` и угонит сессию, а `Payload` декодируется одной командой Base64 без ключа. Для браузера используйте BFF с `HttpOnly`-cookie и хранением сессии в Redis, а в JWT передавайте только публичные клеймы и короткий `exp`.

## 5. Как это выглядит в БД (пример строк)

```sql
-- Таблица хранения ключей идемпотентности для повторно безопасных POST-запросов.
CREATE TABLE idempotency_keys (
    -- Клиентский ключ из заголовка Idempotency-Key.
    idempotency_key VARCHAR(128) NOT NULL,
    -- Владелец запроса: изоляция ключей между разными пользователями.
    user_id         VARCHAR(64)  NOT NULL,
    -- SHA-256 / HMAC отпечаток канонического тела запроса для защиты от подмены payload.
    request_hash    VARCHAR(128) NOT NULL,
    -- HTTP-статус исходного ответа, который вернём при точном повторе.
    status_code     INT          NOT NULL,
    -- Сериализованное тело исходного ответа (JSONB).
    response_body   JSONB        NOT NULL,
    -- Срок хранения записи для фоновой очистки старых ключей (TTL).
    expires_at      TIMESTAMPTZ  NOT NULL,
    -- Составной первичный ключ гарантирует уникальность в рамках пары (user_id, idempotency_key).
    PRIMARY KEY (user_id, idempotency_key)
);
```

Таблица `idempotency_keys` в PostgreSQL (как заголовок `Idempotency-Key`, ключ идемпотентности, защищающий от дублей при повторах, где суффикс `_v2` в `fingerprint_v2` позволяет бесшовно мигрировать алгоритм хеширования, делает `POST /checkout` безопасным при повторных сетевых запросах):

| idempotency_key | user_id | request_hash | status_code | response_body | expires_at |
| --- | --- | --- | --- | --- | --- |
| `idem-9a8b7c` | `usr-1042` | `sha256:e3b0…91a` | `202` | `{"orderId":"7c1a…01","status":"Pending"}` | `2026-04-03 10:15:00Z` |
| `idem-4d5e6f` | `usr-1087` | `sha256:8f14…2bc` | `202` | `{"orderId":"7c1a…02","status":"Pending"}` | `2026-04-03 10:18:22Z` |
| `idem-112233` | `usr-1042` | `sha256:a94a…77f` | `409` | `{"title":"Version conflict","status":409}` | `2026-04-03 10:20:05Z` |

## 6. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Observability/Hardening/HttpCacheHeaders.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Hardening/HttpCacheHeaders.cs): настройка заголовков HTTP-кэширования и `Cache-Control` на ответах API.
- [`backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowWebHardeningExtensions.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowWebHardeningExtensions.cs): конфигурация защитных заголовков, лимитов тела запроса и web hardening.
- [`backend/libs/ProductsFlow.Kernel.Platform/Validation/FluentValidationResultMapper.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Platform/Validation/FluentValidationResultMapper.cs): преобразование ошибок `FluentValidation` в структурированные ошибки API.
- [`backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/RedisBffSessionStore.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/RedisBffSessionStore.cs): хранение браузерных сессий BFF в Redis вместо передачи JWT в JavaScript.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. Основы HTTP и семантика REST (~1 мин).**
> «Проектирование веб-API начинается с точной семантики HTTP. Методы делятся по безопасности и идемпотентности. `GET` безопасен и идемпотентен, `PUT` и `DELETE` меняют состояние, но остаются идемпотентными, а `POST` по умолчанию не идемпотентен. Поэтому для критичных операций вроде создания заказа или платежа мы требуем заголовок `Idempotency-Key` и сохраняем отпечаток запроса в БД. Статус-коды задают ясный контракт для клиентов и балансировщиков: `202 Accepted` для асинхронной саги, `401` при отсутствии аутентификации, `403` при нехватке прав, `409 Conflict` при гонке версий и `429` с `Retry-After` при срабатывании Rate Limiter. Ошибки отдаём в формате `ProblemDetails` (RFC 9457) с `traceId`, скрывая внутренние исключения».
>
> **2. CORS и HTTP-кэширование (~1 мин).**
> «На собеседованиях часто путают роль CORS. Это ограничение безопасности внутри браузера, а не firewall на сервере. Сервер лишь сообщает браузеру через заголовки `Access-Control-Allow-*`, каким origin-ам доверяет. Чтобы снизить нагрузку на бэкенд, мы применяем стандартное HTTP-кэширование: `Cache-Control` (публичный для каталога и `private, no-store` для персональных данных, как в `HttpCacheHeaders.cs`) и условные запросы `ETag` / `If-None-Match` с ответом `304 Not Modified`, которые экономят трафик и сериализацию».
>
> **3. JSON-сериализация и валидация (~1 мин).**
> «В современном .NET я использую `System.Text.Json`, так как он парсит UTF-8 напрямую поверх `Span<byte>` с минимальными аллокациями и поддерживает source generation. На практике важно кэшировать экземпляр `JsonSerializerOptions`, фиксировать `camelCase` и никогда не передавать деньги через `float` или `double`. Проверку входных команд выносим в `FluentValidation`, а ошибки переводим через `FluentValidationResultMapper` в предсказуемый ответ до обращения к БД или доменному агрегату».
>
> **4. Cookies vs JWT на практике (~1 мин).**
> «Выбор между Cookie и JWT зависит от типа клиента. Хранить access и refresh JWT в `localStorage` браузера опасно, потому что любая XSS-уязвимость украдёт токен. Поэтому в ProductsFlow браузер общается со Storefront BFF по защищённой cookie (`HttpOnly; Secure; SameSite=Lax`), а токены и сессия хранятся зашифрованными в Redis через `RedisBffSessionStore` (хранилище сессий BFF в Redis с обратимым шифрованием AES-256-GCM, где слово `Cipher` в отличие от `Hasher` означает шифрование в обе стороны). Такая схема закрывает доступ сразу при логауте или блокировке. JWT как Bearer-токен мы применяем внутри периметра для межсервисных вызовов после Keycloak Token Exchange, где нужна stateless-проверка подписи по JWKS и короткий TTL».
>
> **5. Эволюция API без поломок (~1 мин).**
> «Чтобы клиенты не ломались при релизах, мы соблюдаем обратную совместимость. Новые опциональные поля добавляем в текущей версии, а удаление полей, смену типов или семантики выносим в новую версию (`/api/v2/...`) с постепенным выводом старой версии по метрикам трафика».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `401` vs `403` | «Когда возвращать 404 вместо 403?» | Когда сам факт существования чужого ресурса раскрывает данные (защита от перебора ID и BOLA). Подробнее: `security-cryptography-owasp-jwt-jwks.md`. |
| `Idempotency-Key` | «А что если клиент прислал тот же ключ, но с другим телом запроса?» | Сервер сверяет сохранённый `request_hash` (SHA-256 или HMAC) с новым телом и возвращает `409 Conflict` или `422`, не исполняя операцию повторно. |
| `JWT` | «Как проверить подпись JWT без похода в Keycloak на каждый запрос?» | Сервис кэширует публичные ключи JWKS (`/.well-known/jwks.json`), проверяет подпись `RS256` локально и обновляет кэш при новом `kid`. Подробнее: `security-keycloak-token-exchange-middleware.md`. |
| `CORS` | «Когда браузер НЕ отправляет preflight `OPTIONS`?» | При так называемых «простых запросах»: `GET`, `HEAD` или `POST` с `text/plain` или `application/x-www-form-urlencoded` без кастомных заголовков вроде `Authorization`. |
| `HTTP/1.1` vs `HTTP/2` | «Зачем переходить на HTTP/2 и HTTP/3?» | HTTP/2 добавляет бинарный фрейминг, мультиплексирование потоков в одном TCP-соединении и сжатие заголовков HPACK. HTTP/3 (QUIC поверх UDP) убирает TCP Head-of-Line Blocking. Подробнее: `networking-http-tls-grpc-contracts.md`. |
