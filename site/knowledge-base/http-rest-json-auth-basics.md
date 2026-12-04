# HTTP, REST, JSON, валидация и базовые схемы аутентификации

Фундаментальный конспект уровня **Junior → Middle** по веб-разработке на ASP.NET Core: анатомия HTTP-запроса и ответа, семантика методов и статус-кодов, идемпотентность REST, работа CORS и кэш-заголовков, сериализация через `System.Text.Json`, валидация `FluentValidation` и сравнение Cookies vs JWT.

## 1. HTTP-методы: безопасность (Safe) и идемпотентность

| Метод | Безопасный (не меняет состояние)? | Идемпотентный (N вызовов = 1 вызов)? | Типичный пример в REST API |
| --- | --- | --- | --- |
| `GET` | Да | Да | Получить карточку заказа `GET /api/v1/orders/{id}` |
| `HEAD` | Да | Да | Проверить `ETag` / `Content-Length` без тела |
| `PUT` | Нет | **Да** | Полная замена ресурса или upsert по известному ID |
| `DELETE` | Нет | **Да** | Удаление ресурса (повторный вызов не меняет итог) |
| `POST` | Нет | **Нет** (без `Idempotency-Key`) | Создание заказа, запуск checkout |
| `PATCH` | Нет | Зависит от операции | Частичное обновление полей (JSON Merge Patch / JSON Patch) |

- **Статус-коды, которые нужно знать наизусть:**
  - `200 OK`, `201 Created` (с заголовком `Location`), `202 Accepted` (асинхронная задача принята, например сага), `204 No Content`.
  - `304 Not Modified` (клиент прислал `If-None-Match` с совпадающим `ETag` (тег версии ресурса HTTP — позволяет клиенту слать If-None-Match и получать лёгкий 304 Not Modified без повторной передачи JSON) — экономим трафик).
  - `400 Bad Request` (битый JSON/синтаксис), `401 Unauthorized` (не аутентифицирован — нет/протух токен), `403 Forbidden` (аутентифицирован, но нет прав на этот ресурс), `404 Not Found`, `409 Conflict` (версия устарела / дубль), `422 Unprocessable Entity` (валидный JSON, но нарушены бизнес-правила), `429 Too Many Requests` (+ `Retry-After` (стандартный HTTP-заголовок задержки перед повтором — сообщает клиенту точное окно ожидания при 429 Too Many Requests)).
  - `500 Internal Server Error`, `502 Bad Gateway`, `503 Service Unavailable`, `504 Gateway Timeout`.

## 2. CORS, кэширование (`ETag` / `Cache-Control`) и `ProblemDetails`

- **CORS (Cross-Origin Resource Sharing):** ограничение **браузера**, а не сервера (curl и Postman игнорируют CORS). При запросах с другого Origin (схема + хост + порт) с кастомными заголовками или `Content-Type: application/json` браузер сначала отправляет preflight `OPTIONS`. **Никогда** не сочетайте `AllowAnyOrigin()` с `AllowCredentials()` — стандарт это запрещает ради безопасности cookie.
- **HTTP-кэширование:**
  - `Cache-Control: public, max-age=60, stale-while-revalidate=30` — для публичных каталогов.
  - `Cache-Control: private, no-store` — для персональных и платёжных данных.
  - `ETag: "v42"` + `If-None-Match: "v42"` → сервер возвращает `304 Not Modified` без тела (и тот же `If-Match` используется для Optimistic Concurrency в REST!).
- **RFC 9457 (`ProblemDetails` (единый стандарт ответа об ошибке (RFC 9457) — машиночитаемый JSON вместо произвольных строк)):** единый JSON-формат ошибок (`type`, `title`, `status`, `detail`, `traceId`, `errors`), чтобы фронтенд и мобильные клиенты парсили ошибки предсказуемо и никогда не видели сырые stack trace.

## 3. `System.Text.Json` и `FluentValidation`

- **Почему `System.Text.Json`, а не `Newtonsoft.Json`:** встроен в .NET, работает поверх `ReadOnlySpan<byte>` (срез памяти только для чтения без копирования — Span означает «окно» поверх существующего буфера без новых аллокаций в куче) / `Utf8JsonReader` прямо в UTF-8 без промежуточных строк UTF-16, аллоцирует в разы меньше памяти и поддерживает **Source Generation** (`[JsonSerializable]`) для AOT и минимального старта.
- **Тонкости сериализации:**
  - Всегда единая политика `JsonNamingPolicy.CamelCase`.
  - Деньги (`decimal`) — следите за точностью; в JSON иногда сериализуют как `decimal` или минорные единицы (`long`), но **никогда** `double`/`float`!
  - `JsonSerializerOptions` нужно **кэшировать** (синглтон) — создание нового `new JsonSerializerOptions()` на каждый вызов перестраивает кеш метаданных и резко просаживает CPU/память.
- **Валидация на входе:** `FluentValidation` отделяет правила валидации DTO/команд от самих моделей, легко тестируется юнит-тестами и проверяет инварианты до попадания в доменный слой.

## 4. Аутентификация: Session Cookie vs JWT

| Критерий | Session Cookie (BFF + Redis) | Stateless JWT (Bearer Token) |
| --- | --- | --- |
| Где хранится в браузере | Cookie `HttpOnly; Secure; SameSite=Lax` (недоступна JS) | В памяти SPA (в `localStorage` уязвима к XSS!) |
| Мгновенный отзыв (Logout / бан) | **Да** — удалили ключ в Redis, и доступ закрыт | **Нет** без чёрного списка — живёт до `exp` |
| Защита от атак | Нужна защита от CSRF (`SameSite` + Antiforgery) | Не подвержена CSRF, но чувствительна к XSS и утечке токена |
| Где лучше применять | Браузерные приложения через BFF (`Storefront`) | Межсервисное взаимодействие (gRPC/HTTP), мобильные клиенты |

- **Устройство JWT:** `Header.Payload.Signature` в Base64Url. **Важно:** `Payload` **не зашифрован**, а только закодирован (Base64) и подписан криптографической подписью (`RS256` / `ES256`) — никогда не кладите в JWT пароли или секреты!

## 5. Как это выглядит в БД (пример строк)

Таблица `idempotency_keys` (PostgreSQL — как HTTP-заголовок `Idempotency-Key` (ключ идемпотентности — защищает от дублей при ретраях; суффикс _v2 в fingerprint_v2 позволяет бесшовно мигрировать алгоритм хеширования) делает `POST /checkout` безопасным при повторных сетевых запросах):

| idempotency_key | user_id | request_hash | status_code | response_body | expires_at |
| --- | --- | --- | --- | --- | --- |
| `idem-9a8b7c` | `usr-1042` | `sha256:e3b0…91a` | `202` | `{"orderId":"7c1a…01","status":"Pending"}` | `2026-04-03 10:15:00Z` |
| `idem-4d5e6f` | `usr-1087` | `sha256:8f14…2bc` | `202` | `{"orderId":"7c1a…02","status":"Pending"}` | `2026-04-03 10:18:22Z` |
| `idem-112233` | `usr-1042` | `sha256:a94a…77f` | `409` | `{"title":"Version conflict","status":409}` | `2026-04-03 10:20:05Z` |

## 6. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Observability/Hardening/HttpCacheHeaders.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Hardening/HttpCacheHeaders.cs) — настройка заголовков HTTP-кэширования и `Cache-Control` на ответах API.
- [`backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowWebHardeningExtensions.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowWebHardeningExtensions.cs) — конфигурация защитных заголовков, лимитов тела запроса и web hardening.
- [`backend/libs/ProductsFlow.Kernel.Platform/Validation/FluentValidationResultMapper.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Platform/Validation/FluentValidationResultMapper.cs) — преобразование ошибок `FluentValidation` в структурированные ошибки API.
- [`backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/RedisBffSessionStore.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/RedisBffSessionStore.cs) — хранение браузерных сессий BFF в Redis вместо передачи JWT в JavaScript.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. Основы HTTP и семантика REST (~1 мин).**
> «Проектирование веб-API начинается с уважения к семантике HTTP. Методы делятся по двум осям: безопасность и идемпотентность. `GET` безопасен и идемпотентен, `PUT` и `DELETE` меняют состояние, но идемпотентны, а `POST` по умолчанию не идемпотентен — поэтому для критичных операций вроде создания заказа или платежа мы требуем заголовок `Idempotency-Key` и сохраняем отпечаток запроса в БД. Статус-коды тоже несут точный контракт для клиентов и балансировщиков: `202 Accepted` для асинхронной саги, `401` когда нет аутентификации, `403` когда нет прав, `409 Conflict` при гонке версий, `429` с `Retry-After` при срабатывании Rate Limiter. Для единого формата ошибок используем `ProblemDetails` (RFC 9457) с `traceId`, никогда не отдавая наружу внутренние исключения».
>
> **2. CORS и HTTP-кэширование (~1 мин).**
> «Частая путаница на базовых собеседованиях — CORS. Это политика безопасности браузера, а не способ закрыть API от хакеров; сервер просто сообщает браузеру через заголовки `Access-Control-Allow-*`, каким origin-ам доверяет. Для снижения нагрузки на бэкенд используем стандартные механизмы HTTP-кэширования: `Cache-Control` (публичный для каталога, `private, no-store` для персональных данных — как в `HttpCacheHeaders.cs`) и условные запросы `ETag` / `If-None-Match` с ответом `304 Not Modified`, которые экономят полосу и время сериализации».
>
> **3. JSON-сериализация и валидация (~1 мин).**
> «В современном .NET стандарт де-факто — `System.Text.Json`, потому что он парсит UTF-8 напрямую поверх `Span<byte>` с минимальными аллокациями и умеет в source generation. Главные практические мелочи: обязательно кэшировать экземпляр `JsonSerializerOptions`, фиксировать `camelCase` и никогда не передавать деньги через `float`/`double`. Входную валидацию команд выносим в `FluentValidation`, а ошибки маппим через `FluentValidationResultMapper` в предсказуемый ответ до того, как данные дойдут до БД или доменного агрегата».
>
> **4. Cookies vs JWT на практике (~1 мин).**
> «Выбор между Cookie и JWT зависит от клиента. Для браузера хранить access/refresh JWT в `localStorage` небезопасно — любая XSS-уязвимость украдёт токен. Поэтому в ProductsFlow браузер общается со Storefront BFF по защищённой cookie (`HttpOnly; Secure; SameSite=Lax`), а сами токены и сессия лежат зашифрованными в Redis (`RedisBffSessionStore` (шифратор сессий BFF — слово Cipher (в отличие от Hasher) означает обратимое шифрование в обе стороны (AES-256-GCM))). Это даёт мгновенный отзыв доступа при логауте или блокировке. А JWT как Bearer-токен идеально работает внутри периметра — для межсервисных вызовов после Keycloak Token Exchange, где важна stateless-проверка подписи по JWKS и короткий TTL».
>
> **5. Эволюция API без поломок (~1 мин).**
> «Чтобы клиенты не падали при релизах, мы соблюдаем обратную совместимость: добавлять новые опциональные поля можно в текущей версии, а удаление полей, смену типов или семантики выносим в новую версию (`/api/v2/...`) с плавным выводом старой версии из эксплуатации по метрикам трафика».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `401` vs `403` | «Когда возвращать 404 вместо 403?» | Когда сам факт существования чужого ресурса — утечка (защита от перебора ID / BOLA). Подробнее → `security-cryptography-owasp-jwt-jwks.md`. |
| `Idempotency-Key` | «А что если клиент прислал тот же ключ, но с другим телом запроса?» | Сравниваем сохраненный `request_hash` (SHA-256/HMAC) с новым телом и возвращаем `409 Conflict` / `422`, не исполняя запрос повторно. |
| `JWT` | «Как проверить подпись JWT без похода в Keycloak на каждый запрос?» | Сервис кэширует публичные ключи JWKS (`/.well-known/jwks.json`) и проверяет подпись `RS256` локально, обновляя кэш по `kid`. Подробнее → `security-keycloak-token-exchange-middleware.md`. |
| `CORS` | «Когда браузер НЕ отправляет preflight `OPTIONS`?» | При так называемых «простых запросах» (`GET`/`HEAD`/`POST` с `text/plain` или `application/x-www-form-urlencoded` без кастомных заголовков вроде `Authorization`). |
| `HTTP/1.1` vs `HTTP/2` | «Зачем переходить на HTTP/2 и HTTP/3?» | HTTP/2 даёт бинарный фрейминг, мультиплексирование потоков в одном TCP и сжатие заголовков HPACK; HTTP/3 (QUIC поверх UDP) убирает TCP Head-of-Line Blocking. Подробнее → `networking-http-tls-grpc-contracts.md`. |
