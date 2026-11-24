# ProductsFlow.Catalog.IdentityClient — Памятка слоя

Изолированный инфраструктурный HTTP-адаптер к доверенному сервису **`Identity`** (`GET /api/v1/users/me`), реализующий интерфейс `IIdentityGateway` из `Catalog.Application`.

Предназначен для проверки **актуальных полномочий пользователя в реальном времени** на мутирующих и защищённых операциях (`Create`, `Update`, `Activate`, `Deactivate`, `Delete`, `UpsertImage`, `DeleteImage`, `GetAudit`, проверка прав администратора) — без кэширования токенов, без утечек секретов в логи/ошибки и с минимальными аллокациями на горячем пути авторизации.

---

## Структура слоя

```text
ProductsFlow.Catalog.IdentityClient/
├── Inject.cs                                              # AddCatalogIdentityClient: SocketsHttpHandler + IOptionsMonitor + RedactLoggedHeaders + Metrics
├── CatalogIdentityClientOptions.cs                        # BaseAddress, TimeoutSeconds (5s), MaxResponseContentBufferBytes (64 KB), PooledConnectionLifetimeSeconds (120s)
├── HttpIdentityGateway.cs                                 # IIdentityGateway: zero-alloc Span токен-проверка, потоковый JsonDocument.ParseAsync, UTF-8 ValueEquals
├── CatalogIdentityClientMetrics.cs                        # Meter ("ProductsFlow.Catalog.IdentityClient"): requests + duration_ms через стековый TagList
└── CatalogIdentityClientLog.cs                            # [LoggerMessage] Source Generator для 5xx/сетевых/контрактных отказов (0 утечек токенов!)
```

---

## Жёсткие правила слоя

1. **Никакого локального кэширования полномочий:** каждый вызов `FetchCurrentUserAsync` запрашивает актуальный статус `is_active` и `role` напрямую в `Identity`, чтобы заблокированный пользователь или разжалованный администратор **немедленно** терял право на запись в `Catalog`.
2. **Строгая изоляция токенов между параллельными пользователями:** `Authorization: Bearer <token>` устанавливается исключительно в per-request объекте `HttpRequestMessage` и **никогда** в `client.DefaultRequestHeaders`.
3. **Запрет утечки секретов в журналы и тексты ошибок:**
   - в DI включён `.RedactLoggedHeaders(["Authorization", "Cookie", "Set-Cookie"])` (токен скрыт даже при `LogLevel.Trace`);
   - тело ошибочного ответа `Identity` и текст сетевых исключений **никогда** не пробрасываются в `DomainError` и не попадают в логи [`CatalogIdentityClientLog`](CatalogIdentityClientLog.cs).
4. **Безопасность HTTP-транспорта:**
   - `AllowAutoRedirect = false` — защищает от утечки заголовка `Authorization` на сторонний домен при компрометации или `302 Found`;
   - `UseCookies = false` — исключает разделение сессионных cookie между разными пользователями в пуле обработчиков `IHttpClientFactory`;
   - валидация `BaseAddress` на старте (`ValidateOnStart`) запрещает адреса с учётными данными (`user:pass@`), `query`, `fragment` и не-HTTP(S) схемами.
5. **Точное разделение отмены вызывающего и внутреннего таймаута:** если отменён внешний `cancellationToken` (`HttpContext.RequestAborted`), исключение `OperationCanceledException` пробрасывается наверх; если сработал внутренний `HttpClient.Timeout`, возвращается структурированная ошибка `IDENTITY_UNAVAILABLE` (`503`).

---

## Теоретическая основа слоя

### 1. Зачем нужен синхронный HTTP-вызов в `Identity`, если в `Catalog` есть проекция `OwnerReadModel`

В `Catalog` сознательно используется **гибридная модель согласованности** по критичности сценария:
- **Чтение витрины (`ListProducts`, `ListProductCards`, `SearchProducts`):** допустима Eventual Consistency (секундная задержка) — статус владельца `owner_is_active` читается локально из `OwnerReadModel` / Read-Model БД / OpenSearch за **0 HTTP-вызовов**.
- **Авторизация команд записи (`Create`, `Update`, `Delete`, `GetAudit`):** критична к мгновенному отзыву доступа! Если администратор только что заблокировал скомпрометированный аккаунт в `Identity`, событие в RabbitMQ может ещё лететь 50–200 мс, а синхронный вызов `GET /api/v1/users/me` отсечёт злоумышленника мгновенно (и именно поэтому `ProductAuthorizer` всегда вызывается **до открытия транзакции БД**, чтобы не держать соединение SQL Server во время HTTP round-trip!).

### 2. Жизненный цикл `HttpClient`, Socket Exhaustion (`TIME_WAIT`) и проблема DNS в Kubernetes

В .NET работа с `HttpClient` содержит две знаменитые ловушки на противоположных концах спектра:

1. **Ловушка №1 — `using var client = new HttpClient()` на каждый запрос:**
   - Каждый `HttpClient` создаёт собственный пул сокетов. При `Dispose()` TCP-сокет не освобождается мгновенно — ядро Linux переводит его в состояние **`TIME_WAIT`** на 60 секунд (RFC 793).
   - Под нагрузкой в 300–500 RPS мгновенно заканчиваются эфемерные порты ОС (обычно ~28 000) → приложение падает с **`SocketException: Address already in use` (Socket Exhaustion)**.
2. **Ловушка №2 — вечный `static HttpClient` без ротации соединений:**
   - В Kubernetes при rolling-update подов `identity-service` или изменении headless Service DNS-запись начинает указывать на новые IP-адреса.
   - Вечный `HttpClient` продолжает держать открытые keep-alive TCP-соединения к старым подам (пока они не умрут) и **никогда не видит новые поды** — нагрузка распределяется неравномерно, а при переключении трафика случаются всплески ошибок!

**Эталонное решение в .NET (`Inject.cs`):**
```csharp
.ConfigurePrimaryHttpMessageHandler(serviceProvider => new SocketsHttpHandler
{
    PooledConnectionLifetime = TimeSpan.FromSeconds(options.PooledConnectionLifetimeSeconds), // по умолчанию 120 сек
    AllowAutoRedirect = false,
    UseCookies = false
})
```
- `SocketsHttpHandler` переиспользует открытые keep-alive соединения между тысячами запросов (**0 socket exhaustion** и экономия на TLS handshake).
- Как только конкретное TCP-соединение достигает возраста `PooledConnectionLifetime` (2 минуты), оно мягко закрывается после завершения текущего запроса, а следующее открывается заново через свежий **DNS-резолвинг** — идеальный баланс производительности и Kubernetes-дружелюбности!

### 3. Ограничение памяти ответа (`MaxResponseContentBufferSize = 64 КБ < 85 КБ LOH`) + `HttpCompletionOption.ResponseContentRead`

```csharp
client.MaxResponseContentBufferSize = options.MaxResponseContentBufferBytes; // 64 * 1024
using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
```
Почему важны **оба** параметра одновременно:
1. **`HttpCompletionOption.ResponseContentRead`:** заставляет `HttpClient.Timeout` охватывать не только получение HTTP-заголовков, но и **полную загрузку тела ответа** (защита от «медленного тела» — Slowloris / зависшего стрима после `200 OK`, что проверено тестом `DistinguishesBodyTimeoutNetworkFailureAndCallerCancellationAsync`).
2. **`MaxResponseContentBufferSize = 64 КБ`:** гарантирует, что даже если скомпрометированный прокси или баг в `Identity` отдаст ответ в 100 МБ, `HttpClient` немедленно прервёт чтение на 65 536 байтах (`HttpRequestException` → `IDENTITY_UNAVAILABLE`). Более того, **64 КБ строго меньше порога 85 КБ**, поэтому буфер ответа **никогда не попадает в Large Object Heap (LOH)**!
3. **`JsonDocumentOptions { MaxDepth = 16 }`:** защищает от JSON-бомб с тысячами вложенных объектов (`{"a":{"a":{"a":...}}}`), способных переполнить стек парсера.

### 4. Классификация HTTP-статусов и контрактная совместимость с Python

| Ответ `Identity` | Внутренний исход (метрика `outcome`) | Прикладная ошибка (`DomainError`) | Почему именно так |
|---|---|---|---|
| `200 OK` + валидный профиль (`{ ... }` или `{ "data": { ... } }`) | `ok` | — (`Result.Success`) | Поддерживаются оба формата ответа (плоский и обёрнутый в `data`) для 100% паритета с Python-сервисом. |
| Пустой/битый токен (пробелы, `\r\n`, управляющие символы) | `denied` | `PRODUCT_ACCESS_DENIED` (`403`) | Отсекается локально за наносекунды **до создания HTTP-запроса** (защита от CRLF Header Injection!). |
| `401 Unauthorized`, `403 Forbidden`, `404 Not Found` | `denied` | `PRODUCT_ACCESS_DENIED` (`403`) | Невалидный токен или удалённый пользователь не получают доступа. |
| `302`, `400`, `429`, `500`, `502`, `503`, `504` | `unavailable` | `IDENTITY_UNAVAILABLE` (`503`) | Внешний сбой или попытка редиректа не маскируется под ошибку прав пользователя. |
| Повреждённый JSON, `id == Guid.Empty`, неизвестная роль, `is_active` не `bool` | `unavailable` | `IDENTITY_UNAVAILABLE` (`503`) | Fail-closed: повреждённый контракт никогда не выдаёт полномочия. |
| Сетевой сбой, переполнение 64 КБ, внутренний `HttpClient.Timeout` | `unavailable` | `IDENTITY_UNAVAILABLE` (`503`) | Логируется Warning с типом исключения (без токена). |
| Внешняя отмена (`cancellationToken.IsCancellationRequested`) | `cancelled` | Проброс `OperationCanceledException` | Позволяет Kestrel/воркеру корректно прервать обработку при обрыве клиентского соединения. |

---

## Карта паттернов слоя

| Паттерн | Где реализован в коде | Зачем нужен |
|---|---|---|
| **Gateway / Anti-Corruption Adapter** | [`HttpIdentityGateway.cs`](HttpIdentityGateway.cs) | Изолирует `Catalog.Application` от HTTP-транспорта, snake_case-схемы JSON и кодов состояния `Identity`. |
| **Fail-Closed Security** | `HttpIdentityGateway.FetchCurrentUserAsync` & `ReadUser` | Любая аномалия (редирект, повреждённый JSON, пустой GUID, неизвестная роль) строго запрещает доступ. |
| **Typed HttpClient (`IHttpClientFactory`)** | [`Inject.cs`](Inject.cs) | Управляет пулом `SocketsHttpHandler`, ротацией DNS и централизованной конфигурацией заголовков/маскирования. |
| **Early Local Rejection** | `HttpIdentityGateway.IsValidToken` | Отбрасывает пустые и содержащие `\r\n`/пробелы токены до выделения `HttpRequestMessage` и похода в сеть. |
| **Observability (Metrics + Source-Gen Logs)** | [`CatalogIdentityClientMetrics.cs`](CatalogIdentityClientMetrics.cs), [`CatalogIdentityClientLog.cs`](CatalogIdentityClientLog.cs) | Даёт полную видимость деградации `Identity` (latency p95/p99, доля `unavailable`/`denied`) с кардинальностью тегов = 4. |
| **Options Monitor + Startup Validation** | [`CatalogIdentityClientOptions.cs`](CatalogIdentityClientOptions.cs), [`Inject.cs`](Inject.cs) | Поддерживает hot-reload настроек и гарантирует fail-fast при неверном `BaseAddress` на старте. |

---

## Конструкции C# и внутреннее устройство .NET в этом слое

### 1. Zero-Alloc валидация токена через `ReadOnlySpan<char>` вместо LINQ `token.Any(...)`
До рефакторинга проверка `token.Any(character => char.IsWhiteSpace(character) || char.IsControl(character))` на **каждом** авторизованном запросе:
- боксила `string` в интерфейс `IEnumerable<char>` (вызов виртуальных методов `MoveNext()`/`Current` на каждый символ JWT-токена длиной 300–800 символов!);
- аллоцировала объект перечислителя `CharEnumerator` в Gen 0.

После рефакторинга [`HttpIdentityGateway.IsValidToken`](HttpIdentityGateway.cs) итерируется по **`ReadOnlySpan<char>`** обычным `for`-циклом: JIT разворачивает чтение символов в прямую арифметику указателей с устранением проверок границ массива (bounds-check elimination) — **0 аллокаций и в разы быстрее на длинных JWT**.

### 2. Прямой парсинг `JsonDocument.ParseAsync(stream)` без двойного копирования `ReadAsByteArrayAsync()`
До рефакторинга `await response.Content.ReadAsByteArrayAsync()` выделял новый `byte[]` и копировал туда буфер, уже находящийся внутри `HttpContent`, а затем `JsonDocument.Parse(body)` ещё раз обрабатывал его.
- Сейчас мы вызываем `await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken)` и передаём уже буферизованный (ограниченный 64 КБ) поток напрямую в `await JsonDocument.ParseAsync(stream, JsonOptions, cancellationToken)` — **минус одна аллокация массива и одно копирование памяти на каждый запрос**, при сохранении полного контроля `MaxResponseContentBufferSize` и `Timeout`!

### 3. UTF-8 литералы (`"data"u8`, `"id"u8`, `"role"u8`, `"is_active"u8`) и `JsonElement.ValueEquals("admin"u8)`
В [`HttpIdentityGateway.ReadUser`](HttpIdentityGateway.cs):
- `body.TryGetProperty("is_active"u8, ...)` ищет свойство напрямую по UTF-8 байтам буфера `JsonDocument`, минуя перекодировку имени свойства из UTF-16 (`string`) в UTF-8.
- Ранее `role.GetString()` вызывался **дважды** (при проверке `is not ("user" or "admin")` и при создании `new IdentityUser(...)`), аллоцируя две одинаковые строки в куче!
- Сейчас `roleElement.ValueEquals("user"u8)` и `roleElement.ValueEquals("admin"u8)` сравнивают сырые UTF-8 байты без единой аллокации `string` и возвращают интернированные строковые константы, привязанные к `IdentityRole.User` / `IdentityRole.Admin`.

### 4. `Stopwatch.GetTimestamp()` + `Stopwatch.GetElapsedTime(...)` (.NET 7+) и стековый `TagList`
- `Stopwatch.GetTimestamp()` возвращает `long` (0 аллокаций в отличие от `Stopwatch.StartNew()`).
- В [`CatalogIdentityClientMetrics`](CatalogIdentityClientMetrics.cs) теги передаются через **`struct TagList`** по `in`-ссылке (`this.requests.Add(1, in tags)`) — 0 аллокаций массива `KeyValuePair<string, object?>[]` на каждый вызов!

### 5. Фильтры исключений (`catch ... when`) и сохранение исходного стека
```csharp
catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
{
    RecordMetric("cancelled", startedAt);
    throw;
}
catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException or OperationCanceledException)
```
Использование `when`-фильтра в CLR проверяет условие **до раскрутки стека (stack unwinding)**, а `throw;` (без аргумента) сохраняет оригинальный stack trace. Если же `cancellationToken` НЕ был отменён, `OperationCanceledException` (который `HttpClient` бросает при собственном таймауте!) проваливается во второй `catch` и корректно превращается в `IDENTITY_UNAVAILABLE`.

---

## Антипаттерны, которые мы рассмотрели и осознанно НЕ взяли

| Антипаттерн | В чём скрытая опасность | Что используем вместо него |
|---|---|---|
| **`new HttpClient()` на каждый запрос или вечный `static HttpClient` без `PooledConnectionLifetime`** | Первый вызывает socket exhaustion (`TIME_WAIT`), второй «прилипает» к старым IP подов в Kubernetes после rolling-update. | `IHttpClientFactory` + `SocketsHttpHandler { PooledConnectionLifetime = 2m }`. |
| **Запись токена в `client.DefaultRequestHeaders.Authorization`** | При параллельных запросах пользователей A и B на одном клиенте происходит утечка чужих прав доступа! | Изолированный `HttpRequestMessage` с заголовком `Authorization` на каждый вызов. |
| **Кэширование результата `/api/v1/users/me` на 1–5 минут** | Заблокированный или разжалованный пользователь сможет продолжать удалять и менять товары до истечения кэша. | Прямой некэшируемый запрос для мутаций + асинхронный `OwnerReadModel` только для публичного чтения. |
| **Включённые `AllowAutoRedirect = true` или `UseCookies = true`** | Риск отправки bearer-токена на чужой хост по `302` и смешивания cookie-сессий разных пользователей в одном пуле обработчиков. | Явно `AllowAutoRedirect = false` и `UseCookies = false` (подтверждено реальными Kestrel-тестами в `HttpIdentityTransportTests`). |
| **Логирование заголовков HTTP без `RedactLoggedHeaders` или возврат тела ответа в `DomainError`** | Утечка действующих JWT/bearer-токенов и внутренних стектрейсов `Identity` в ELK/Loki и клиенту. | `.RedactLoggedHeaders(["Authorization", "Cookie", "Set-Cookie"])` + `[LoggerMessage]` без секретов. |
| **LINQ `token.Any(...)` и двойной `role.GetString()` на горячем пути авторизации** | Лишние аллокации перечислителей и строк на каждом мутирующем запросе API. | Zero-alloc цикл по `ReadOnlySpan<char>` и UTF-8 `roleElement.ValueEquals("admin"u8)`. |
| **`HttpCompletionOption.ResponseHeadersRead` без контроля размера буфера** | Зависшее или гигантское тело ответа может вызывать OOM / попадание в LOH либо обойти таймаут. | `HttpCompletionOption.ResponseContentRead` + `MaxResponseContentBufferSize = 64 KB` (< LOH 85 KB). |
