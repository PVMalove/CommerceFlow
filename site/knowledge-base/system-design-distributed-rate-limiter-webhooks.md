# System Design кейсы: Распределённый Rate Limiter и приёмник Webhooks

Разбор двух популярных задач на **System Design** интервью для Senior .NET-инженеров: проектирование распределённого Rate Limiter на 20+ подах с Redis Lua и Fail-Open деградацией, а также отказоустойчивого приёмника и отправителя Webhooks (HMAC-верификация, `webhook_inbox` (таблица входящих вебхуков Inbox: почтовая метафора Outbox/Inbox сразу задаёт направление потока и гарантию дедупликации), `SKIP LOCKED`, защита от Replay-атак и штормов).

## 1. Кейс А: Распределённый Rate Limiter (20+ подов, 20 000 RPS)

### Выбор алгоритма

| Алгоритм | Плюсы | Минусы | Где применять |
| --- | --- | --- | --- |
| **Fixed Window** | Простейший (`INCR` + `EXPIRE`), занимает 8 байт на ключ. | **Boundary Burst:** на стыке 00:59 и 01:00 клиент проталкивает **×2 лимита**. | Грубые анти-DDoS лимиты, где всплеск ×2 допустим. |
| **Sliding Window Log** | Абсолютная точность (Redis `ZSET` с timestamp). | Дорого по RAM: хранит **каждый** запрос внутри окна. | Низкие лимиты (например, 5 SMS в час на номер). |
| **Sliding Window Counter** | Два счётчика (прошлое и текущее окно) с весовой интерполяцией занимают ~16 байт и почти убирают boundary burst. | Минимальная аппроксимация (~0.1% погрешности). | Общесистемный API Rate Limit (лучший баланс памяти и точности). |
| **Token Bucket** | Разрешает контролируемые короткие всплески (`burst`) при стабильной средней скорости (`refill_rate`). | Чуть сложнее состояние (два поля: `tokens` и `last_refill`). | Публичные API, клиенты с пачками запросов, квоты партнёров. |

### Почему нужен Redis Lua-скрипт (атомарность без гонок)

Если C#-код делает отдельные вызовы `GET`, затем проверку и `INCR`, между ними на 20 подах возникает гонка (TOCTOU Race Condition), и лимит пробивается.

Проблему снимает атомарный **Lua-скрипт (`EVALSHA`)** внутри Redis. Главный поток Redis выполняет его без прерываний за ~50 мкс: читает `tokens` и `last_ts`, доливает токены по времени самого Redis (`redis.call('TIME')`, исключая Clock Skew между подами), списывает 1 токен, обновляет `EXPIRE` и возвращает `[allowed, remaining, retry_after_ms]`.

```lua
-- Атомарный Token Bucket в Redis (вызывается через EVALSHA).
-- KEYS[1] — ключ ведра, ARGV[1] — capacity (burst), ARGV[2] — refill_rate (токенов/сек), ARGV[3] — TTL сек.
local key = KEYS[1]
local capacity = tonumber(ARGV[1])
local rate = tonumber(ARGV[2])
local ttl = tonumber(ARGV[3])

-- Берём единое время сервера Redis, чтобы рассинхрон часов (Clock Skew) на 20 подах не ломал расчёт.
local time = redis.call('TIME')
local now = tonumber(time[1]) + tonumber(time[2]) / 1000000

local data = redis.call('HMGET', key, 'tokens', 'last_ts')
local tokens = tonumber(data[1]) or capacity
local last_ts = tonumber(data[2]) or now

-- Доливаем токены пропорционально прошедшему времени, но не выше capacity.
local delta = math.max(0, now - last_ts)
tokens = math.min(capacity, tokens + delta * rate)

local allowed = 0
local retry_after_ms = 0
if tokens >= 1 then
    allowed = 1
    tokens = tokens - 1
else
    -- Считаем точное окно ожидания для HTTP-заголовка Retry-After.
    retry_after_ms = math.ceil((1 - tokens) / rate * 1000)
end

-- Сохраняем новое состояние и обновляем TTL, чтобы неактивные ключи вычищались сами.
redis.call('HMSET', key, 'tokens', tokens, 'last_ts', now)
redis.call('EXPIRE', key, ttl)
return { allowed, math.floor(tokens), retry_after_ms }
```

- При отказе сервис всегда возвращает `429 Too Many Requests` и заголовки `Retry-After` (стандартный HTTP-заголовок задержки перед повтором: сообщает клиенту точное окно ожидания при 429 Too Many Requests), `X-RateLimit-Limit` и `X-RateLimit-Remaining`.
- Политика при падении Redis зависит от контура. Для публичной витрины и каталога включают **Fail-Open с локальным fallback-лимитом в памяти пода** (`RateLimit / PodCount * 1.5`), чтобы сбой Redis не остановил бизнес. Для SMS, оплат и логина (защита от перебора паролей и списания денег) выбирают **Fail-Closed** либо жёсткий локальный лимит.
- При 20 000 RPS сетевой RTT в Redis на каждый HTTP-запрос добавляет 1-2 мс и перегружает кластер. Под такую нагрузку применяют **Local Quota Batching**: раз в 200 мс под «выкупает» у Redis пачку из 50 токенов и раздаёт её локально за наносекунды.

## 2. Кейс Б: Надёжный приёмник и отправитель Webhooks (платежи / партнёры)

```text
[Payment Gateway] --(POST + X-Signature + X-Timestamp)--> [Webhook Edge API]
       |  (ответ 200 OK за < 30 мс!)                             |
       |                                        1. Verify HMAC-SHA256 (FixedTimeEquals)
       |                                        2. Check |now - timestamp| <= 5 min (Replay!)
       |                                        3. INSERT INTO webhook_inbox ON CONFLICT DO NOTHING
       v                                                         |
[Partner доволен, не ретраит]                  [Background Workers: SKIP LOCKED]
                                                                 |
                                               4. Обработка домена / запуск Saga (идемпотентно)
```

> **Главная ошибка:** выполнять бизнес-логику заказа и синхронные походы в смежные микросервисы прямо в HTTP-обработчике вебхука (либо проверять HMAC после парсинга JSON вместо сырых байтов). Платёжный шлюз оборвёт медленный запрос по таймауту 3-5 секунд и обрушит на сервис шторм повторов. Приёмник должен только проверить подпись, атомарно положить событие в `webhook_inbox` и мгновенно ответить `200 OK`.

### Пять критических требований к приёмнику Webhooks

1. **Быстрый `200 OK` без тяжёлой логики в HTTP-запросе.** Платёжные шлюзы держат таймаут 3-5 секунд. Если ходить в три микросервиса прямо из контроллера, шлюз посчитает доставку неудачной и завалит сервис ретраями. Edge-контроллер проверяет подпись, **сохраняет сырое событие в `webhook_inbox`** (PostgreSQL) и отдаёт ответ за 10-20 мс.
2. **Криптографическая проверка и защита от Replay.** Контроллер вычисляет `HMAC-SHA256(secret, timestamp + "." + rawBody)` строго по **сырым байтам** тела до парсинга JSON, сверяет подпись через `CryptographicOperations.FixedTimeEquals` и отклоняет события старше 5 минут (`Replay Attack`).
3. **Идемпотентность по `external_event_id`.** Ограничение `UNIQUE (provider, external_event_id)` вместе с `ON CONFLICT DO NOTHING` гарантирует, что повторная доставка от провайдера мгновенно получит `200 OK` без двойного зачисления платежа.
4. **Асинхронная обработка воркерами (`SKIP LOCKED`) и Out-of-Order.** Фоновые воркеры забирают события пачками с exponential backoff, full jitter и переводом в DLQ после `N` попыток. Если `payment.refunded` приходит раньше `payment.succeeded`, конечный автомат саги или заказа корректно учитывает порядок переходов.
5. **Исходящие Webhooks (Outbound).** При отправке вебхуков наружу сервис использует изолированный пул `HttpClient`, жёсткий таймаут 5 с, защиту от **SSRF** (запрет `127.0.0.1`, `10.0.0.0/8`, `169.254.169.254` после DNS-резолва) и отдельный **Circuit Breaker на каждого партнёра**, чтобы один упавший получатель не забил общую очередь доставки другим.

```csharp
// Проверка подписи вебхука и защита от Replay Attack до парсинга JSON.
public bool VerifySignature(string rawBody, long unixTimestamp, string receivedHex, byte[] secretKey)
{
    // 1. Отсекаем устаревшие и поддельные перехваченные запросы (окно ±5 минут).
    var now = _timeProvider.GetUtcNow().ToUnixTimeSeconds();
    if (Math.Abs(now - unixTimestamp) > 300)
    {
        return false;
    }

    // 2. Считаем HMAC-SHA256 строго по сырому телу: переформатированный JSON сломает подпись.
    var payloadBytes = Encoding.UTF8.GetBytes($"{unixTimestamp}.{rawBody}");
    var expectedHash = HMACSHA256.HashData(secretKey, payloadBytes);
    var receivedHash = Convert.FromHexString(receivedHex);

    // 3. FixedTimeEquals защищает от timing-атак, когда злоумышленник подбирает подпись побайтово.
    return CryptographicOperations.FixedTimeEquals(expectedHash, receivedHash);
}
```

## 3. Как это выглядит в БД (пример строк)

Схема и пример записей таблицы `webhook_inbox` (PostgreSQL: дедупликация входящих платёжных событий по `UNIQUE (provider, external_event_id)` и конкурентная обработка воркерами):

```sql
CREATE TABLE webhook_inbox (
    -- Внутренний идентификатор записи входящего вебхука.
    id VARCHAR(32) PRIMARY KEY,
    -- Код внешнего провайдера ('yookassa', 'stripe'), чтобы ID разных систем не пересекались.
    provider VARCHAR(32) NOT NULL,
    -- Идентификатор события на стороне провайдера: ключ дедупликации повторных доставок.
    external_event_id VARCHAR(128) NOT NULL,
    -- Тип доменного события провайдера для маршрутизации внутри воркера.
    event_type VARCHAR(64) NOT NULL,
    -- Статус жизненного цикла ('Pending', 'Processed', 'DeadLetter').
    status VARCHAR(32) NOT NULL DEFAULT 'Pending',
    -- Число выполненных попыток обработки для расчёта exponential backoff и порога DLQ.
    attempts INT NOT NULL DEFAULT 0,
    -- Время следующей попытки после транзиентного сбоя (NULL для готовых или финальных записей).
    next_retry_at TIMESTAMPTZ NULL,
    -- Время приёма вебхука: используется для FIFO и партиционирования по дате.
    received_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    -- Физическая гарантия идемпотентности для INSERT ... ON CONFLICT DO NOTHING.
    CONSTRAINT uq_webhook_inbox_provider_event UNIQUE (provider, external_event_id)
);

-- Частичный индекс держит в памяти только ожидающие обработки вебхуки, игнорируя 'Processed'.
CREATE INDEX ix_webhook_inbox_pending_retry
ON webhook_inbox (next_retry_at NULLS FIRST, received_at ASC)
WHERE status = 'Pending';
```

| id | provider | external_event_id | event_type | status | attempts | next_retry_at | received_at |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `wh-701` | `yookassa` | `evt_99a1b2` | `payment.succeeded` | `Processed` | `1` | `NULL` | `2026-04-02 10:20:01Z` |
| `wh-702` | `yookassa` | `evt_99a1b3` | `payment.canceled` | `Pending` | `2` | `2026-04-02 10:21:15Z` | `2026-04-02 10:20:10Z` |
| `wh-703` | `stripe` | `evt_3Pq8x9` | `charge.refunded` | `DeadLetter` | `8` | `NULL` | `2026-04-02 09:40:00Z` |

## 4. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowRateLimitPolicies.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowRateLimitPolicies.cs): политики Rate Limiting на периметре API (разделение ключей, burst, `429` и `Retry-After`).
- [`backend/libs/ProductsFlow.Persistence.Postgres/EntityFramework/Configurations/CommandInboxRowConfiguration.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Persistence.Postgres/EntityFramework/Configurations/CommandInboxRowConfiguration.cs): схема таблицы Inbox с уникальным ключом дедупликации (тот же паттерн для `webhook_inbox`).
- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Repositories/PostgresIdempotencyKeyRepository.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Repositories/PostgresIdempotencyKeyRepository.cs): безопасная идемпотентная вставка в PostgreSQL без гонок.
- [`backend/libs/ProductsFlow.Kernel.Platform/Resilience/ProductsFlowCircuitBreaker.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Platform/Resilience/ProductsFlowCircuitBreaker.cs): изоляция сбойных внешних получателей через Circuit Breaker.

## 5. Развёрнутый рассказ для интервью (~5 минут)

> **1. Распределённый Rate Limiter: алгоритмы и границы (~1 мин).**
> «Когда на System Design просят спроектировать распределённый Rate Limiter на 20 подов, я начинаю с выбора алгоритма и цены по памяти. Fixed Window дёшев, но пропускает двойной всплеск на границе минуты. Sliding Window Log точен, но тратит RAM пропорционально RPS. Для продакшена я выбираю **Token Bucket** (если нужны контролируемые burst-всплески) либо **Sliding Window Counter** (два счётчика с интерполяцией дают константную память и почти убирают boundary burst). При превышении мы всегда отдаём `429 Too Many Requests` с `Retry-After`, а реальный IP клиента определяем строго через доверенный `ForwardedHeaders`».
>
> **2. Атомарность в Redis и деградация (~1 мин).**
> «Чтобы 20 подов не устраивали гонку между `GET` и `INCR`, проверку и списание токена выполняет один атомарный **Redis Lua-скрипт (`EVALSHA`)** по времени самого Redis (`TIME`), а не по часам приложений. При очень высоком RPS вместо сетевого похода на каждый запрос мы включаем локальное квотирование: под выкупает пачку токенов на 200 мс вперёд. Отказ Redis тоже проектируем заранее: для публичного API работает **Fail-Open с локальным in-memory fallback-лимитом**, чтобы сбой кэша не положил сервис, а для логина или SMS ставим Fail-Closed».
>
> **3. Приёмник Webhooks: быстрый ACK и безопасность (~1 мин).**
> «В приёме платёжных вебхуков главная ошибка заключается в выполнении всей бизнес-логики заказа прямо внутри HTTP-обработчика. Внешний шлюз держит жёсткий таймаут и при задержке начинает шторм ретраев. Поэтому наш Edge-эндпоинт делает ровно три быстрых шага за 15 мс: проверяет `HMAC-SHA256` по сырому телу через `CryptographicOperations.FixedTimeEquals`, отсекает Replay-атаки по окну `X-Timestamp` (±5 минут) и пишет событие в `webhook_inbox` с уникальным индексом `(provider, external_event_id)` и `ON CONFLICT DO NOTHING`, сразу отвечая `200 OK`».
>
> **4. Асинхронная обработка и идемпотентность (~1 мин).**
> «Дальше фоновые воркеры (либо Outbox в RabbitMQ и MassTransit Saga) забирают новые записи из `webhook_inbox` через `FOR UPDATE SKIP LOCKED` с exponential backoff и full jitter. Уникальный ключ делает дубли от провайдера полностью безвредными. При устойчивом сбое событие уходит в Dead Letter с алертом дежурному инженеру и возможностью безопасно перепроиграть его после фикса».
>
> **5. Исходящие Webhooks и изоляция партнёров (~1 мин).**
> «Когда мы сами отправляем вебхуки десяткам партнёров, добавляются два обязательных слоя. Первый: защита от **SSRF** с блокировкой приватных подсетей и `169.254.169.254` после DNS-резолва. Второй: **per-tenant изоляция** через отдельный Circuit Breaker (как `ProductsFlowCircuitBreaker.cs`) и квоту очередей на каждого партнёра, чтобы один тормозящий сервер клиента не парализовал доставку всем остальным».

## 6. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `Redis Cluster` + Lua | «Как поведёт себя твой Lua-скрипт в Redis Cluster, если он трогает несколько ключей?» | В Redis Cluster все ключи одного Lua-скрипта обязаны лежать в одном hash-слоте. Для этого используем hash tags: `{user:1042}:tokens` и `{user:1042}:ts`. |
| `X-Forwarded-For` спуфинг | «А что если злоумышленник сам присылает случайный заголовок `X-Forwarded-For` на каждый запрос, чтобы обойти IP Rate Limit?» | В ASP.NET Core настраиваем `ForwardedHeadersMiddleware` со строгими `KnownProxies` и `KnownIPNetworks` (только наш Ingress или LB) и `ForwardLimit = 1`, отбрасывая недоверенные заголовки клиента. |
| `Webhook` порядок событий | «Что делать, если вебхук `payment.refunded` пришёл раньше `payment.succeeded`?» | Храним в таблице состояния монотонную версию и приоритет статусов либо в Saga откладываем несогласованное событие на короткий retry-интервал, не отправляя его сразу в DLQ. |
| `webhook_inbox` рост таблицы | «Через полгода в `webhook_inbox` будет 500 млн строк: что будет с индексами и `VACUUM`?» | Внедряем дневное или недельное **партиционирование по `received_at`** (`DROP TABLE` старой партиции за миллисекунду вместо тяжёлого `DELETE` и bloat), а дедупликацию в окне 7 дней держим индексом на активных партициях. |
| `Local Quota Batching` | «Какой компромисс у пачечного выкупа токенов у Redis?» | Небольшая потеря точности (например, при падении пода с 30 неиспользованными токенами). Для очень низких лимитов вроде 5 req/min batching отключаем и ходим в Redis напрямую. |
