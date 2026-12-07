# System Design с нуля: Back-of-the-Envelope расчёты, паттерны масштабирования и Trade-offs

Конспект уровня **Senior и Staff / System Design** для 45-60 минутной архитектурной секции. Внутри собраны 6-шаговый фреймворк ответа, инженерная математика «на салфетке» (RPS, закон Литтла, пулы БД, сетевая полоса, диск с `RF=3`, Redis 80/20, партиции Kafka), матрица паттернов масштабирования и честные компромиссы.

## 1. 6-шаговый фреймворк System Design (45 минут)

| Этап | Время | Что фиксируем у доски |
| --- | --- | --- |
| 1. Требования и SLO | 0-6 мин | Функциональные сценарии (MVP из 3-4 фич) и нефункциональные рамки: DAU/RPS, соотношение Read/Write, p95/p99 latency, Availability (99.9% или 99.95%), зоны Strong и Eventual Consistency. |
| 2. Capacity Estimation | 6-12 мин | Пиковый RPS, Concurrency (закон Литтла), размер пула БД, сетевой трафик, объём диска за N лет, RAM кэша, число партиций Kafka. |
| 3. API и границы (DDD) | 12-18 мин | Контракты REST и gRPC, идемпотентность (`Idempotency-Key`), границы сервисов (Bounded Contexts) и Database-per-Service. |
| 4. High-Level схема | 18-26 мин | Путь запроса от клиентов через Edge/CDN и BFF/Gateway к сервисам, базам данных (Polyglot Persistence), брокерам (Outbox/Saga), кэшу и поиску. |
| 5. Deep Dive (2-3 узла) | 26-38 мин | Глубокий разбор по запросу интервьюера: анти-овербукинг (частичный индекс и CAS), 3-фазный Checkout, Cache Stampede, шардирование или Webhooks. |
| 6. Отказы и Trade-offs | 38-45 мин | Поведение при падении БД, Redis, брокера или провайдера, режимы деградации (Fail-Open и Fail-Fast), Observability (RED/USE, `traceparent`) и цена выбранных решений. |

## 2. Математика «на салфетке» (Back-of-the-Envelope)

| Метрика | Формула | Пример расчёта (Checkout + Витрина) |
| --- | --- | --- |
| **Средний RPS** | `(DAU × req_per_user) / 86 400` *(для счёта в уме удобно делить на `10^5`)* | `1 000 000 × 20 / 86 400 ≈ 230 RPS` |
| **Пиковый RPS** | `Avg RPS × Peak Factor (3-5×)` | `230 × 4 ≈ 920 RPS` (при 15% записей получаем ~140 Write RPS) |
| **Concurrency (Литтл)** | `L = Peak RPS × Latency_sec` | `500 RPS × 0.08 с = 40` одновременных запросов, пул PG `≈ 40 × 1.4 ≈ 60` |
| **Полоса сети** | `Peak RPS × Payload_KB / 1024` (МБ/с, умножаем на 8 для Мбит/с) | `10 000 RPS × 10 КБ / 1024 ≈ 98 МБ/с` (~780 Мбит/с) |
| **Диск за N лет** | `Writes/day × Payload × 365 × Years × 1.4 (индексы) × RF(3)` | `1M writes/day × 4 КБ × 365 × 3 × 1.4 × 3 ≈ 18.4 ТБ` |
| **RAM для Redis (80/20)** | `Daily Read Payload × 0.20 × 1.3 (оверхед + COW fork)` | 20% горячих карточек плюс 30% запас под структуры и RDB `fork()` |
| **Партиции Kafka** | `ceil(Peak Write msg/s / 1 000)` *(с запасом под рост реплик)* | `500 Write msg/s` дают 6-12 партиций для параллелизма подов |

> **Главная ошибка:** начинать рисовать шардирование, Kafka и десятки микросервисов до подсчёта RPS и закона Литтла. Один узел PostgreSQL с Read-репликами, PgBouncer и короткими транзакциями спокойно выдерживает сотни Write RPS. Преждевременное шардирование сразу приносит кросс-шардовые запросы и болезненные миграции без реальной потребности.

## 3. Паттерны масштабирования: какую задачу какой механизм решает

| Узкое место | Инженерное решение | Честный Trade-off (цена) |
| --- | --- | --- |
| **10 000+ RPS чтения витрины** | CDN и HTTP `ETag 304`, затем L1 `MemoryCache` (TTL + jitter), L2 Redis (Single-Flight + Fail-Open) и Read-Replicas. | Eventual consistency (лаг в секунды) и необходимость кросс-под инвалидации (`LISTEN/NOTIFY` или события брокера). |
| **Исчерпание пула БД на записи** | 3-фазный Checkout (весь сетевой I/O вынесен за пределы SQL-транзакции) и PgBouncer в Transaction mode. | Сложнее код, нужно обрабатывать `409 Conflict` при гонке версий. В Transaction mode PgBouncer нельзя опираться на session-level state. |
| **Двойные списания и овербукинг** | `Idempotency-Key` (HMAC), частичный уникальный индекс `WHERE status = 'Active'`, Outbox/Inbox и Saga. | Eventual consistency статуса и фоновая очистка (retention) таблиц `idempotency_keys`, `outbox` и `inbox`. |
| **Каскадный отказ внешней зависимости** | Bulkhead (`SemaphoreSlim`/`ConcurrencyLimiter`), Circuit Breaker, 5% Retry Budget и Full Jitter. | В состоянии `Open` часть легитимных запросов получает `503` (Fail-Fast ради выживания платформы). |
| **Приёмник Webhooks (всплески)** | Быстрый приёмник: проверка HMAC (`FixedTimeEquals`), `INSERT INTO webhook_inbox ON CONFLICT DO NOTHING`, ответ `200 OK` (<50 мс) и пул воркеров на `SKIP LOCKED`. | Обработка становится асинхронной. Нужны DLQ и мониторинг глубины очереди. |
| **Рост БД > 1 сервера** | Сначала вертикальный рост, Read-Replicas и партиционирование (`RANGE`), и только потом шардирование по `tenant_id` или `sku`. | Кросс-шардовые запросы превращаются в fan-out (Scatter-Gather), усложняются миграции и 2PC. |

Пример быстрого идемпотентного приёма вебхука в PostgreSQL (укладывается в 50 мс и не зависит от скорости бизнес-обработки):

```sql
-- Приёмник вебхука фиксирует входящее событие атомарно за один round-trip в БД.
-- ON CONFLICT DO NOTHING гасит повторные доставки провайдера без гонок SELECT + INSERT.
INSERT INTO webhook_inbox (provider_event_id, provider, payload, received_at, status)
VALUES (@eventId, @provider, @payload::jsonb, NOW(), 'Pending')
ON CONFLICT (provider, provider_event_id) DO NOTHING;

-- Воркеры в фоне конкурентно разбирают пачки без взаимных блокировок строк.
WITH batch AS (
    SELECT id
    FROM webhook_inbox
    WHERE status = 'Pending'
    ORDER BY received_at ASC
    LIMIT 50
    -- SKIP LOCKED пропускает строки, уже захваченные соседними воркерами.
    FOR UPDATE SKIP LOCKED
)
UPDATE webhook_inbox w
SET status = 'Processing', locked_at = NOW()
FROM batch
WHERE w.id = batch.id
RETURNING w.id, w.provider_event_id, w.payload;
```

## 4. Как это выглядит в БД (пример расчётной матрицы capacity)

Таблица `capacity_estimates` (пример фиксации расчётов System Design для трёх контуров ProductsFlow):

| service_contour | peak_rps | p95_target_ms | concurrency_littles_law | storage_engine | scaling_strategy |
| --- | --- | --- | --- | --- | --- |
| `Catalog Storefront` | `10 000` (read) | `25` | `250` in-flight | PG Read-Replica + Redis + OpenSearch | L1/L2 Cache + Single-Flight + ETag |
| `Order Checkout` | `500` (write) | `300` | `50` (PG pool ~60-80) | PG Primary + Kafka + RabbitMQ | 3-фазный Checkout + Outbox + Saga |
| `Support Webhooks` | `2 000` (burst) | `50` (ingest) | `100` in-flight | PG `webhook_inbox` | `SKIP LOCKED` воркеры + DLQ |

## 5. Код в проекте ProductsFlow

- [`backend/services/Order/src/Core/ProductsFlow.Order.Application/Checkout/CheckoutCommandHandler.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Core/ProductsFlow.Order.Application/Checkout/CheckoutCommandHandler.cs): эталонная реализация 3-фазного Checkout.
- [`backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/RedisBffPublicCache.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/RedisBffPublicCache.cs): fail-open кэш витрины в Redis.
- [`backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Resilience/BffRetryBudget.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Resilience/BffRetryBudget.cs): реализация 5% Retry Budget против Retry Storm.
- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/SearchSingleFlightCoordinator.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/SearchSingleFlightCoordinator.cs): Single-Flight координатор против Cache Stampede.
- [`backend/loadtests/k6/catalog.js`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/loadtests/k6/catalog.js): нагрузочный профиль k6 для проверки SLO.

## 6. Развёрнутый рассказ для интервью (~5 минут)

> **1. С чего начинаю System Design (~1 мин).**
> «На архитектурной секции я не начинаю сразу рисовать квадратики баз данных. Первые 5-6 минут я фиксирую рамки: какие 3-4 бизнес-сценария входят в MVP и какие у них целевые SLO. Я уточняю DAU, пиковый RPS отдельно на чтение и запись, p95/p99 задержки и целевую доступность. Отдельно отмечаю, где нужна строгая консистентность (деньги, эксклюзивная бронь актива), а где допустима итоговая (витрина каталога, поиск, аналитика)».
>
> **2. Цифры «на салфетке» (~1 мин).**
> «За следующие 5 минут я прикидываю порядок величин. От DAU и числа запросов на пользователя перехожу к среднему и пиковому RPS (обычно `×4`). По **закону Литтла** (`L = λ × W`) оцениваю число одновременных запросов в полёте и размер пула соединений БД: например, 500 RPS при задержке 0.08 с дают 40 in-flight, значит нужен пул на 60-80 соединений или PgBouncer. Затем считаю пиковую полосу сети, объём диска на 3-5 лет с коэффициентом `×1.4` на индексы и фактором репликации `RF=3`, объём горячего кэша Redis по правилу 80/20 с запасом на `fork()` COW и число партиций Kafka. Эти цифры сразу показывают, нужен ли шардинг или хватит одного мощного PostgreSQL с Read-репликами».
>
> **3. Разделение контуров и Polyglot Persistence (~1.5 мин).**
> «Дальше я раскладываю архитектуру по границам доменов. Внешний трафик идёт через CDN и BFF/Gateway, который берёт на себя Auth, CSRF, Rate Limit и изоляцию каналов Web и iOS. Внутри сервисы общаются синхронно по gRPC только там, где нужен немедленный ответ вроде актуальной котировки, а в остальных местах развязываются через брокеры. Для каждого контекста выбираю подходящее хранилище: PostgreSQL для ACID-сделок, идемпотентности, частичных уникальных индексов и Outbox, MongoDB или OpenSearch для полиморфных карточек и поиска, Redis для сессий и L2-кэша витрины».
>
> **4. Проверка на прочность и честные Trade-offs (~1.5 мин).**
> «В финале я прогоняю дизайн через четыре сценария отказа. Двойной клик пользователя закрывают `Idempotency-Key` (ключ идемпотентности: защищает от дублей при ретраях, а суффикс `_v2` в `fingerprint_v2` позволяет бесшовно мигрировать алгоритм хеширования) и HMAC. Падение брокера между записью и публикацией закрывают Transactional Outbox и Inbox. Замедление внешней зависимости сдерживают 3-фазный Checkout вне транзакции БД, Bulkhead, Circuit Breaker и 5% Retry Budget. При падении Redis витрина уходит в Fail-Open под защитой Single-Flight, а checkout вообще не верит кэшу. В конце честно называю цену: eventual consistency на витринах с лагом 100-300 мс, расходы на эксплуатацию брокеров и регулярная retention-очистка таблиц Outbox и Inbox».

## 7. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| «Хватит одного PostgreSQL + реплики» | «А на каком объёме ты всё-таки пойдёшь в шардирование?» | Когда упираемся в потолок записи (IOPS, WAL или CPU Primary) либо в размер рабочего набора и бэкапов на одном узле. Сначала режем нагрузку кэшем, R/W-сплитом и партиционированием, а затем шардируем по `tenant_id` или `sku` (подробнее в `databases-postgresql-vacuum-sharding-mssql.md`). |
| «L1 MemoryCache + L2 Redis» | «Как синхронизировать L1-кэш на 20 подах при изменении цены?» | Короткий TTL с jitter на L1 плюс кросс-под инвалидация через Redis Pub/Sub, RabbitMQ или PostgreSQL `LISTEN/NOTIFY` (как в `Identity` ProductsFlow). |
| «PgBouncer в Transaction mode» | «Что сломается при переходе на Transaction Pooling?» | Всё, что привязано к сессии: `LISTEN/NOTIFY`, временные таблицы, session-level `SET` и классические серверные `PREPARE` (в PgBouncer >= 1.21 и Npgsql нужна совместимая конфигурация). |
| «Приёмник Webhooks через `SKIP LOCKED`» | «А если вебхуки придут не по порядку (сначала `Paid`, потом `Created`)?» | Храним монотонную версию, конечный автомат статусов или watermark. Старое событие не откатывает более свежее финальное состояние, а конфликт фиксируется для сверки. |
| «5% Retry Budget» | «Почему обычных 3 ретраев на каждом сервисе недостаточно?» | На трёх слоях `3 × 3 × 3 = 27×` усиление трафика (**Retry Storm**) добивает деградирующую зависимость. Retry Budget жёстко ограничивает долю повторов от живого трафика (подробнее в `resilience-rate-limiter-bulkhead-circuit-breaker.md`). |
