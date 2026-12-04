# System Design кейсы: Распределённый Rate Limiter и приёмник Webhooks

Практический разбор двух самых популярных архитектурных задач на **System Design** интервью для Senior .NET-инженеров: 1) проектирование распределённого Rate Limiter на 20+ подах с Redis Lua и Fail-Open деградацией; 2) проектирование отказоустойчивого приёмника и отправителя Webhooks (HMAC-верификация, `webhook_inbox` (таблица исходящих сообщений (Outbox) — почтовая метафора Outbox/Inbox сразу задаёт направление потока и гарантию доставки), `SKIP LOCKED`, защита от Replay-атак и штормов).

## 1. Кейс А: Распределённый Rate Limiter (20+ подов, 20 000 RPS)

### Выбор алгоритма
| Алгоритм | Плюсы | Минусы | Где применять |
| --- | --- | --- | --- |
| **Fixed Window** | Простейший (`INCR` + `EXPIRE`), 8 байт на ключ. | **Boundary Burst:** на стыке 00:59 и 01:00 клиент проталкивает **×2 лимита**. | Грубые анти-DDoS лимиты, где ×2 всплеск допустим. |
| **Sliding Window Log** | Абсолютная точность (Redis `ZSET` с timestamp). | Дорого по RAM: хранит **каждый** запрос внутри окна. | Низкие лимиты (например, 5 SMS в час на номер). |
| **Sliding Window Counter** | 2 счётчика (прошлое + текущее окно) с весовой интерполяцией → ~16 байт, почти без boundary burst. | Минимальная аппроксимация (~0.1% погрешность). | Общесистемный API Rate Limit (лучший баланс памяти и точности). |
| **Token Bucket** | Разрешает контролируемые короткие всплески (`burst`) при стабильной средней скорости (`refill_rate`). | Чуть сложнее состояние (2 поля: `tokens`, `last_refill`). | Публичные API, клиенты с пачками запросов, квоты партнёров. |

### Почему нужен Redis Lua-скрипт (атомарность без гонок)
- Если делать из C# два отдельных вызова `GET` → проверка → `INCR`, между ними на 20 подах случится гонка (TOCTOU Race Condition) и лимит пробьётся.
- **Решение:** одноатомарный **Lua-скрипт (`EVALSHA`)** в Redis (выполняется в главном потоке Redis без прерываний за ~50 мкс): читает `tokens` и `last_ts`, доливает токены по времени Redis (`redis.call('TIME')`, чтобы не зависеть от Clock Skew подов!), списывает 1 токен, обновляет `EXPIRE` и возвращает `[allowed, remaining, retry_after_ms]`.
- **Ответ клиенту:** при отказе всегда возвращаем `429 Too Many Requests` + заголовки `Retry-After` (стандартный HTTP-заголовок задержки перед повтором — сообщает клиенту точное окно ожидания при 429 Too Many Requests), `X-RateLimit-Limit`, `X-RateLimit-Remaining`.
- **Fail-Open vs Fail-Closed при падении Redis:**
  - Для публичной витрины / каталога: **Fail-Open с локальным fallback-лимитом в памяти пода** (`RateLimit / PodCount * 1.5`), чтобы падение Redis не положило весь бизнес.
  - Для SMS/оплат/логина (защита от перебора паролей и списания денег): **Fail-Closed** или жёсткий локальный лимит.
- **Проблема 20 000 RPS в один Redis:** если каждый HTTP-запрос делает RTT в Redis, это лишние 1–2 мс и нагрузка на Redis. Для очень больших RPS применяют **Local Quota Batching** — под раз в 200 мс «выкупает» у Redis пачку из 50 токенов и раздаёт локально за наносекунды!

## 2. Кейс Б: Надёжный приёмник и отправитель Webhooks (платежи / партнёры)

```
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

### Пять критических требований к приёмнику Webhooks
1. **Быстрый `200 OK` без тяжёлой логики в HTTP-запросе:** платёжные шлюзы держат таймаут 3–5 секунд; если делать тяжёлые запросы или ходить в 3 микросервиса прямо в контроллере, шлюз решит, что доставка упала, и завалит ретраями. Мы только проверяем подпись и **сохраняем сырое событие в `webhook_inbox`** (PostgreSQL) — ответ уходит за 10–20 мс.
2. **Криптографическая проверка + Replay-защита:** считаем `HMAC-SHA256(secret, timestamp + "." + rawBody)` по **сырым байтам** тела до парсинга JSON, сравниваем через `CryptographicOperations.FixedTimeEquals` и отклоняем события старше 5 минут (`Replay Attack`).
3. **Идемпотентность по `external_event_id`:** `UNIQUE (provider, external_event_id)` + `ON CONFLICT DO NOTHING` — дубликаты от провайдера мгновенно возвращают `200 OK` без повторного зачисления платежа!
4. **Асинхронная обработка воркерами (`SKIP LOCKED`) и Out-of-Order:** воркеры забирают события пачками с exponential backoff + full jitter и DLQ после `N` попыток. Если пришёл `payment.refunded` раньше `payment.succeeded`, конечный автомат саги/заказа корректно учитывает порядок переходов.
5. **Если Webhooks отправляем МЫ (Outbound):** изолированный пул `HttpClient`, строгий таймаут 5 с, защита от **SSRF** (запрет `127.0.0.1`, `10.0.0.0/8`, `169.254.169.254` после DNS-резолва), отдельный **Circuit Breaker на каждого партнёра** (чтобы один упавший клиент не забил общую очередь доставки другим!).

## 3. Как это выглядит в БД (пример строк)

Таблица `webhook_inbox` (PostgreSQL — дедупликация входящих платёжных событий по `UNIQUE (provider, external_event_id)` и конкурентная обработка воркерами):

| id | provider | external_event_id | event_type | status | attempts | next_retry_at | received_at |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `wh-701` | `yookassa` | `evt_99a1b2` | `payment.succeeded` | `Processed` | `1` | `NULL` | `2026-04-02 10:20:01Z` |
| `wh-702` | `yookassa` | `evt_99a1b3` | `payment.canceled` | `Pending` | `2` | `2026-04-02 10:21:15Z` | `2026-04-02 10:20:10Z` |
| `wh-703` | `stripe` | `evt_3Pq8x9` | `charge.refunded` | `DeadLetter` | `8` | `NULL` | `2026-04-02 09:40:00Z` |

## 4. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowRateLimitPolicies.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Observability/Hardening/ProductsFlowRateLimitPolicies.cs) — политики Rate Limiting на периметре API (разделение ключей, burst, `429` + `Retry-After`).
- [`backend/libs/ProductsFlow.Persistence.Postgres/EntityFramework/Configurations/CommandInboxRowConfiguration.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Persistence.Postgres/EntityFramework/Configurations/CommandInboxRowConfiguration.cs) — схема таблицы Inbox с уникальным ключом дедупликации (тот же паттерн для `webhook_inbox`).
- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Repositories/PostgresIdempotencyKeyRepository.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/Repositories/PostgresIdempotencyKeyRepository.cs) — безопасная идемпотентная вставка в PostgreSQL без гонок.
- [`backend/libs/ProductsFlow.Kernel.Platform/Resilience/ProductsFlowCircuitBreaker.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Platform/Resilience/ProductsFlowCircuitBreaker.cs) — изоляция сбойных внешних получателей через Circuit Breaker.

## 5. Развёрнутый рассказ для интервью (~5 минут)

> **1. Распределённый Rate Limiter: алгоритмы и границы (~1 мин).**
> «Если на System Design просят спроектировать распределённый Rate Limiter на 20 подов, я сразу начинаю с алгоритма и точности. Fixed Window дёшев, но пропускает двойной всплеск на границе минуты; Sliding Window Log точен, но жрёт память пропорционально RPS. Поэтому для продакшена обычно выбираю либо **Token Bucket** (если нужны контролируемые burst-всплески), либо **Sliding Window Counter** (два счётчика с интерполяцией — константная память и практически без boundary burst). При превышении возвращаем честный `429 Too Many Requests` с `Retry-After` и определяем реальный IP клиента только через доверенный `ForwardedHeaders`».
>
> **2. Атомарность в Redis и деградация (~1 мин).**
> «Чтобы 20 подов не устраивали гонку `GET → INCR`, вся логика проверки и списания токена выполняется атомарно внутри одного **Redis Lua-скрипта (`EVALSHA`)** с использованием времени самого Redis (`TIME`), а не часов приложений. При очень высоком RPS вместо сетевого похода в Redis на каждый запрос применяем локальное квотирование (под забирает пачку токенов на 200 мс вперёд). И обязательно продумываем отказ Redis: для публичного API — **Fail-Open с локальным in-memory fallback-лимитом**, чтобы сбой кэша не уронил сервис, а для чувствительных ручек вроде логина или SMS — Fail-Closed».
>
> **3. Приёмник Webhooks: быстрый ACK и безопасность (~1 мин).**
> «Во втором классическом кейсе — приёме платёжных вебхуков — главная ошибка новичков в том, чтобы проводить всю бизнес-логику заказа прямо в HTTP-обработчике. Внешний шлюз имеет жёсткий таймаут и при задержке начинает шторм ретраев. Поэтому наш Edge-эндпоинт делает строго три быстрых шага за 15 мс: проверяет `HMAC-SHA256` по сырому телу через `CryptographicOperations.FixedTimeEquals`, отсекает Replay-атаки по окну `X-Timestamp` (±5 минут) и записывает событие в таблицу `webhook_inbox` с уникальным индексом `(provider, external_event_id)` и `ON CONFLICT DO NOTHING`, сразу отвечая `200 OK`».
>
> **4. Асинхронная обработка и идемпотентность (~1 мин).**
> «Дальше фоновые воркеры (или Outbox → RabbitMQ/MassTransit Saga) забирают новые записи из `webhook_inbox` через `FOR UPDATE SKIP LOCKED` с exponential backoff + full jitter. Благодаря уникальному ключу дубли от провайдера абсолютно безвредны, а при устойчивом сбое событие уходит в Dead Letter с алертом дежурному инженеру и возможностью безопасного перепроигрывания после фикса».
>
> **5. Исходящие Webhooks и изоляция партнёров (~1 мин).**
> «Если мы сами отправляем вебхуки десяткам партнёров, добавляются две важные вещи: защита от **SSRF** (блокируем приватные подсети и `169.254.169.254` после DNS-резолва) и **per-tenant изоляция** — отдельный Circuit Breaker (как `ProductsFlowCircuitBreaker.cs`) и квота очередей на каждого партнёра, чтобы один тормозящий сервер клиента не парализовал доставку всем остальным».

## 6. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `Redis Cluster` + Lua | «Как поведёт себя твой Lua-скрипт в Redis Cluster, если он трогает несколько ключей?» | В Redis Cluster все ключи одного Lua-скрипта обязаны жить в одном hash-слоте — используем hash tags `{user:1042}:tokens` и `{user:1042}:ts`. |
| `X-Forwarded-For` спуфинг | «А что если злоумышленник сам присылает случайный заголовок `X-Forwarded-For` на каждый запрос, чтобы обойти IP Rate Limit?» | В ASP.NET Core настраиваем `ForwardedHeadersMiddleware` со строгим `KnownProxies`/`KnownIPNetworks` (только наш Ingress/LB) и `ForwardLimit = 1`, отбрасывая недоверенные заголовки клиента! |
| `Webhook` порядок событий | «Что делать, если вебхук `payment.refunded` пришёл раньше `payment.succeeded`?» | Либо в таблице состояния хранить монотонную версию/приоритет статусов, либо в Saga отложить несогласованное событие на короткий retry-интервал, не падая в DLQ сразу. |
| `webhook_inbox` рост таблицы | «Через полгода в `webhook_inbox` будет 500 млн строк — что будет с индексами и `VACUUM`?» | Дневное/недельное **партиционирование по `received_at`** (`DROP TABLE` старой партиции за миллисекунду вместо тяжёлого `DELETE` и bloat), а для дедупликации окна 7 дней — индекс на активных партициях. |
| `Local Quota Batching` | «Какой компромисс у пачечного выкупа токенов у Redis?» | Небольшая потеря точности (если под упал с неиспользованными 30 токенами или при очень низком лимите 5 req/min batching отключаем и идём в Redis напрямую). |
