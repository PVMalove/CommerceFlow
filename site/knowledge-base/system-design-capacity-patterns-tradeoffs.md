# System Design с нуля: Back-of-the-Envelope расчёты, паттерны масштабирования и Trade-offs

Конспект уровня **Senior → Staff / System Design** по прохождению 45–60 минутной архитектурной секции: 6-шаговый фреймворк ответа, инженерная математика «на салфетке» (RPS, закон Литтла, пулы БД, полоса, диск с `RF=3`, Redis 80/20, партиции Kafka), матрица типовых паттернов масштабирования и честные trade-offs.

## 1. 6-шаговый фреймворк System Design (45 минут)

| Этап | Время | Что фиксируем у доски |
| --- | --- | --- |
| 1. Требования и SLO | 0–6 мин | Функциональные сценарии (MVP из 3–4 фич) + нефункциональные: DAU/RPS, Read/Write ratio, p95/p99 latency, Availability (99.9% / 99.95%), где нужна Strong vs Eventual Consistency. |
| 2. Capacity Estimation | 6–12 мин | Пиковый RPS, Concurrency (закон Литтла), пул БД, трафик, объём диска за N лет, RAM кэша, число партиций Kafka. |
| 3. API и границы (DDD) | 12–18 мин | Контракты REST/gRPC, идемпотентность (`Idempotency-Key`), разделение сервисов (Bounded Contexts) и Database-per-Service. |
| 4. High-Level схема | 18–26 мин | Клиенты → Edge/CDN → BFF/Gateway → сервисы → БД (Polyglot Persistence) → брокеры (Outbox/Saga) → кэш/поиск. |
| 5. Deep Dive (2–3 узла) | 26–38 мин | То, о чём спрашивает интервьюер: анти-овербукинг (частичный индекс / CAS), 3-фазный Checkout, Cache Stampede, шардирование или Webhooks. |
| 6. Отказы и Trade-offs | 38–45 мин | Что при падении БД / Redis / брокера / провайдера, деградация (Fail-Open / Fail-Fast), Observability (RED/USE, traceparent) и цена выбранных решений. |

## 2. Математика «на салфетке» (Back-of-the-Envelope)

| Метрика | Формула | Пример расчёта (Checkout + Витрина) |
| --- | --- | --- |
| **Средний RPS** | `(DAU × req_per_user) / 86 400` *(удобно делить на `10^5`)* | `1 000 000 × 20 / 86 400 ≈ 230 RPS` |
| **Пиковый RPS** | `Avg RPS × Peak Factor (3–5×)` | `230 × 4 ≈ 920 RPS` (пусть 15% запись = ~140 Write RPS) |
| **Concurrency (Литтл)** | `L = Peak RPS × Latency_sec` | `500 RPS × 0.08 с = 40` одновременных запросов; пул PG `≈ 40 × 1.4 ≈ 60` |
| **Полоса сети** | `Peak RPS × Payload_KB / 1024` (МБ/с; `× 8` для Мбит/с) | `10 000 RPS × 10 КБ / 1024 ≈ 98 МБ/с` (~780 Мбит/с) |
| **Диск за N лет** | `Writes/day × Payload × 365 × Years × 1.4 (индексы) × RF(3)` | `1M writes/day × 4 КБ × 365 × 3 × 1.4 × 3 ≈ 18.4 ТБ` |
| **RAM для Redis (80/20)** | `Daily Read Payload × 0.20 × 1.3 (оверхед + COW fork)` | `20% горячих карточек + 30% запас под структуры и RDB fork()` |
| **Партиции Kafka** | `ceil(Peak Write msg/s / 1 000)` *(с запасом под рост реплик)* | `500 Write msg/s → 6–12 партиций` (для параллелизма подов) |

## 3. Паттерны масштабирования: какую задачу какой механизм решает

| Узкое место | Инженерное решение | Честный Trade-off (цена) |
| --- | --- | --- |
| **10 000+ RPS чтения витрины** | CDN + HTTP `ETag 304` → L1 `MemoryCache` (TTL + jitter) → L2 Redis (Single-Flight + Fail-Open) → Read-Replicas. | Eventual consistency (секунды лага), нужна кросс-под инвалидация (`LISTEN/NOTIFY` или события брокера). |
| **Исчерпание пула БД на записи** | 3-фазный Checkout (весь сетевой I/O вне SQL-транзакции) + PgBouncer (Transaction mode). | Усложнение кода, обработка `409 Conflict` при гонке версий; в Transaction mode PgBouncer нельзя полагаться на session-level state. |
| **Двойные списания и овербукинг** | `Idempotency-Key` (HMAC) + частичный уникальный индекс `WHERE status = 'Active'` + Outbox/Inbox + Saga. | Eventual consistency статуса, фоновая очистка (retention) таблиц `idempotency_keys` / `outbox` / `inbox`. |
| **Каскадный отказ внешней зависимости** | Bulkhead (`SemaphoreSlim`/`ConcurrencyLimiter`) + Circuit Breaker + 5% Retry Budget + Full Jitter. | В `Open` часть легитимных запросов получает `503` (Fail-Fast ради выживания платформы). |
| **Приёмник Webhooks (всплески)** | Быстрый приёмник: HMAC (`FixedTimeEquals`) → `INSERT INTO webhook_inbox ON CONFLICT DO NOTHING` → `200 OK` (<50 мс) → пул воркеров (`SKIP LOCKED`). | Обработка становится асинхронной; требуется DLQ и мониторинг глубины очереди. |
| **Рост БД > 1 сервера** | Сначала вертикальный рост + Read-Replicas + партиционирование (`RANGE`), и только затем шардирование по `tenant_id`/`sku`. | Кросс-шардовые запросы превращаются в fan-out / Scatter-Gather, усложняются миграции и 2PC. |

## 4. Как это выглядит в БД (пример расчётной матрицы capacity)

Таблица `capacity_estimates` (пример фиксации расчётов System Design для 3 контуров ProductsFlow):

| service_contour | peak_rps | p95_target_ms | concurrency_littles_law | storage_engine | scaling_strategy |
| --- | --- | --- | --- | --- | --- |
| `Catalog Storefront` | `10 000` (read) | `25` | `250` in-flight | PG Read-Replica + Redis + OpenSearch | L1/L2 Cache + Single-Flight + ETag |
| `Order Checkout` | `500` (write) | `300` | `50` (PG pool ~60–80) | PG Primary + Kafka + RabbitMQ | 3-фазный Checkout + Outbox + Saga |
| `Support Webhooks` | `2 000` (burst) | `50` (ingest) | `100` in-flight | PG `webhook_inbox` | `SKIP LOCKED` воркеры + DLQ |

## 5. Код в проекте ProductsFlow

- [`backend/services/Order/src/Core/ProductsFlow.Order.Application/Checkout/CheckoutCommandHandler.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Core/ProductsFlow.Order.Application/Checkout/CheckoutCommandHandler.cs) — эталонная реализация 3-фазного Checkout.
- [`backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/RedisBffPublicCache.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Redis/RedisBffPublicCache.cs) — fail-open кэш витрины в Redis.
- [`backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Resilience/BffRetryBudget.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/Resilience/BffRetryBudget.cs) — реализация 5% Retry Budget против Retry Storm.
- [`backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/SearchSingleFlightCoordinator.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/SearchSingleFlightCoordinator.cs) — Single-Flight координатор против Cache Stampede.
- [`backend/loadtests/k6/catalog.js`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/loadtests/k6/catalog.js) — нагрузочный профиль k6 для проверки SLO.

## 6. Развёрнутый рассказ для интервью (~5 минут)

> **1. С чего начинаю System Design (~1 мин).**
> «На архитектурной секции я никогда не начинаю сразу рисовать квадратики баз данных. Первые 5–6 минут уходят на фиксацию рамок: какие 3–4 бизнес-сценария входят в MVP и какие у них целевые SLO — DAU, пиковый RPS отдельно на чтение и запись, p95/p99 задержки, целевая доступность и главное — где требуется строгая консистентность (деньги, эксклюзивная бронь актива), а где допустима итоговая (витрина каталога, поиск, аналитика)».
>
> **2. Цифры «на салфетке» (~1 мин).**
> «Затем за 5 минут прикидываю порядок величин: от DAU и числа запросов перехожу к среднему и пиковому RPS (обычно `×4`), по **закону Литтла** (`L = λ × W`) оцениваю одновременное число запросов в полёте и размер пула соединений БД (например, 500 RPS × 0.08 с = 40 in-flight → пул 60–80 соединений или PgBouncer). Считаю пиковую полосу сети, объём диска на 3–5 лет с коэффициентом `×1.4` на индексы и фактором репликации `RF=3`, объём горячего кэша Redis по правилу 80/20 с запасом на `fork()` COW и минимальное число партиций Kafka. Эти цифры сразу показывают, нужен ли вообще шардинг или достаточно одного мощного PostgreSQL с Read-репликами».
>
> **3. Разделение контуров и Polyglot Persistence (~1.5 мин).**
> «Дальше я рисую архитектуру по границам доменов: внешний трафик заходит через CDN и BFF/Gateway (который держит Auth, CSRF, Rate Limit и изоляцию каналов Web/iOS), а внутри сервисы общаются синхронно по gRPC только там, где нужен немедленный ответ (например, актуальная котировка), и асинхронно через брокеры — везде, где допустима развязка. Для каждого контекста выбираю своё хранилище: PostgreSQL — для ACID-сделок, идемпотентности, частичных уникальных индексов и Outbox; MongoDB или OpenSearch — для полиморфных карточек и быстрого поиска; Redis — для сессий и L2-кэша витрины».
>
> **4. Проверка на прочность и честные Trade-offs (~1.5 мин).**
> «Самая важная часть секции — разбор отказов и компромиссов. Я прогоняю дизайн через 4 аварии: что будет при двойном клике пользователя (`Idempotency-Key` (ключ идемпотентности — защищает от дублей при ретраях; суффикс _v2 в fingerprint_v2 позволяет бесшовно мигрировать алгоритм хеширования) + HMAC), при падении брокера между записью и публикацией (Transactional Outbox + Inbox), при замедлении внешней зависимости (3-фазный Checkout вне транзакции БД + Bulkhead + Circuit Breaker + 5% Retry Budget) и при падении Redis (витрина деградирует в Fail-Open под защитой Single-Flight, а checkout вообще не верит кэшу). И в финале честно называю цену решения: eventual consistency на витринах (лаг 100–300 мс), операционные расходы на эксплуатацию брокеров и необходимость retention-очистки таблиц Outbox/Inbox».

## 7. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| «Хватит одного PostgreSQL + реплики» | «А на каком объёме ты всё-таки пойдёшь в шардирование?» | Когда упираемся в потолок записи (IOPS/WAL/CPU Primary) или размер рабочего набора/бэкапов на одном узле; сначала режем нагрузку кэшем, R/W-сплитом и партиционированием, затем шардируем по `tenant_id` или `sku`. Подробнее → `databases-postgresql-vacuum-sharding-mssql.md`. |
| «L1 MemoryCache + L2 Redis» | «Как синхронизировать L1-кэш на 20 подах при изменении цены?» | Короткий TTL с jitter на L1 + кросс-под инвалидация через Redis Pub/Sub, RabbitMQ или PostgreSQL `LISTEN/NOTIFY` (как в `Identity` ProductsFlow). |
| «PgBouncer в Transaction mode» | «Что сломается при переходе на Transaction Pooling?» | Всё, что привязано к сессии: `LISTEN/NOTIFY`, временные таблицы, session-level `SET`, и классические серверные `PREPARE` (в свежем PgBouncer ≥ 1.21 / Npgsql нужна совместимая конфигурация). |
| «Приёмник Webhooks через `SKIP LOCKED`» | «А если вебхуки придут не по порядку (сначала `Paid`, потом `Created`)?» | Хранить монотонную версию/статусную машину или watermark: старое событие не откатывает более свежее финальное состояние, а конфликт фиксируется для сверки. |
| «5% Retry Budget» | «Почему обычных 3 ретраев на каждом сервисе недостаточно?» | На 3 слоях `3 × 3 × 3 = 27×` усиление трафика (**Retry Storm**) добивает деградирующую зависимость; Retry Budget жёстко ограничивает долю повторов от живого трафика. Подробнее → `resilience-rate-limiter-bulkhead-circuit-breaker.md`. |
