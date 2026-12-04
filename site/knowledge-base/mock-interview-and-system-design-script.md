# Полные сценарии собеседований: 14 технических вопросов + System Design (Checkout Service)

Два сквозных сценария собеседований уровня Senior .NET / Solutions Architect в формате живого диалога (интервьюер + кандидат по формуле **Суть → Механика → Практический кейс → Компромиссы**).

---

## Часть 1. Техническое собеседование (14 вопросов · 6 блоков)

### Блок 1. Рантайм CLR, управление памятью и сборка мусора

#### Вопрос 1. `.NET Core` vs `.NET Framework` и эволюция GC (DATAS)

- **Суть:** Переход к современному .NET (CoreCLR) — это кроссплатформенный рантайм с резким снижением аллокаций, векторизацией и гибким GC для контейнеров.
- **Механика:** Классический Server GC создаёт кучу и поток GC на каждое логическое ядро. В Kubernetes (например, 16 vCPU и 2 ГБ RAM) это дробит память и приближает `OOMKilled` (убит ядром Linux за превышение лимита RAM (код 137) — при этом graceful shutdown и finally НЕ успевают выполниться). С .NET 8 появился **DATAS** (Dynamic Adaptation to Application Sizes), который динамически адаптирует число активных куч и размер поколений под реальный объём живых данных.
- **Кейс:** После контейнеризации лизингового бэкенда на 8 vCPU базовый footprint на Server GC составлял 1.5 ГБ на холостом ходу; включение DATAS снизило его до ~380 МБ при сохранении throughput на пиках.
- **Компромиссы:** DATAS может запускать чуть больше коротких сборок в переходные периоды; на выделенных монопольных нодах классический Server GC может дать чуть выше пиковый throughput.

#### Вопрос 2. `Span<T>`, `Memory<T>`, LOH и POH

- **Суть:** `Span<T>` / `ReadOnlySpan<T>` (срез памяти только для чтения без копирования — Span означает «окно» поверх существующего буфера без новых аллокаций в куче) — `ref struct` для работы с непрерывной памятью без копирования; `Memory<T>` — безопасная обёртка для передачи через `await`.
- **Механика:** `Span<T>` живёт строго на стеке (`ref byte` + `int length`, не боксится). **LOH** хранит объекты ≥ 85 000 байт, собирается в Gen2 и по умолчанию не уплотняется. **POH** изолирует закреплённые (pinned) массивы для сокетов и нативного I/O, позволяя спокойно дефрагментировать Gen0–Gen2.
- **Кейс:** Замена `string.Substring()` на `ReadOnlySpan<char>` и `Utf8JsonReader` в парсере прайсов поставщиков убрала паузы GC до 400 мс и сократила обработку прайса с 12 с до 1.8 с.
- **Компромиссы:** `Span<T>` нельзя хранить в полях классов, захватывать в лямбдах и держать через `await` — там применяют `Memory<T>` и `ArrayPool<T>.Shared` с обязательным `Return` в `finally`.

### Блок 2. Асинхронность и многопоточность

#### Вопрос 3. Анатомия `async`/`await` и `Task` vs `ValueTask`

- **Суть:** `async`/`await` разворачивается компилятором в `struct` (`IAsyncStateMachine`). `Task` — объект в куче; `ValueTask` (задача-структура — приставка Value предупреждает, что это struct (нельзя await'ить дважды!), экономящий аллокацию при быстром синхронном пути) — `struct`, экономящая аллокацию на синхронном Fast-Path.
- **Механика:** Перед приостановкой проверяется `awaiter.IsCompleted`: при `true` результат берётся сразу без переключения и аллокации; при `false` состояние сохраняется в куче, а `MoveNext` регистрируется через `AwaitUnsafeOnCompleted`.
- **Кейс:** В репозитории кэша с 95% попаданий переход с `Task<Product>` на `ValueTask<Product>` убрал сотни тысяч аллокаций `Task` в Gen0.
- **Компромиссы:** `ValueTask` нельзя `await`-ить дважды, нельзя передавать напрямую в `Task.WhenAll` без `.AsTask()`, и он крупнее ссылки на стеке.

#### Вопрос 4. Sync-over-Async и ThreadPool Starvation

- **Суть:** Блокировка потоков пула вызовами `.Result` / `.Wait()` приводит к голоданию ThreadPool и падению сервиса при низком CPU.
- **Механика:** I/O выполняется ядром ОС (IOCP/epoll), но продолжение требует свободный поток из ThreadPool. Когда все потоки стоят на `.Result`, Hill Climbing добавляет лишь 1–2 потока за 500 мс, и очередь запросов взрывается.
- **Кейс:** В legacy-контроллере `.GetScoreAsync().Result` работал на 5 пользователях, но при 300 RPS уронил сервис за 4 секунды (CPU 8%, ~1000 потоков в дампе, p99 в бесконечность).
- **Компромиссы:** Асинхронность должна быть сквозной; строго синхронные зависимости изолируют через `Channel<T>` и выделенные воркеры.

#### Вопрос 5. Почему нельзя `await` внутри `lock` (`SemaphoreSlim`)

- **Суть:** `lock` (`Monitor.Enter`/`Exit`) привязан к потоку ОС (`Thread Affinity`), а продолжение после `await` может выполниться на другом потоке → `SynchronizationLockException` (ошибка компиляции `CS1996`). Решение — `SemaphoreSlim(1, 1)`.
- **Кейс:** Паттерн Single-Flight при Cache Miss: первый поток идёт в PostgreSQL под `await _semaphore.WaitAsync(callerCt)`, остальные ждут результат.
- **Компромиссы:** `SemaphoreSlim` (облегчённый семафор — суффикс Slim в .NET означает быструю управляемую реализацию внутри одного процесса с поддержкой WaitAsync) не реентерабелен, а `WaitAsync` (асинхронно дождаться задачи с личным CancellationToken — в отличие от синхронного .Wait(), не блокирует поток) обязан стоять строго до `try`, чтобы отмена не вызвала лишний `Release()`.

### Блок 3. Архитектура, агрегаты и периметр API

#### Вопрос 6. DDD: границы агрегатов (Сделка vs Резерв)

- **Суть:** Агрегат — граница одной локальной ACID-транзакции; то, что может согласовываться с задержкой, выносится в отдельный агрегат.
- **Кейс:** Разделили `Deal` (условия, график) и `AssetReservation` (`1 VIN = 1 активная бронь`), чтобы правки черновика не блокировали таблицу активов.
- **Компромиссы:** Требуются асинхронные саги и компенсирующие команды (`ReleaseAssetReservation` (освободить резервирование актива — от глагола release «высвобождать/снимать блокировку» + asset «актив/средство» + reservation «бронь/резерв»)).

#### Вопрос 7. `ForwardedHeaders` до `RateLimiter` и gRPC в Kubernetes

- **Суть:** `UseForwardedHeaders` (встроить в конвейер обработку прокси-заголовков — префикс Use* в ASP.NET Core зарезервирован строго за Middleware) обязан стоять до `UseRateLimiter`, иначе лимитер видит IP Ingress (`10.244.0.1`) и банит всех пользователей разом.
- **gRPC в K8s:** L4 `ClusterIP` залипает долгоживущее HTTP/2-соединение на один Pod.
- **Кейс:** Перевели `Deal → Catalog` на Headless Service (`clusterIP: None`) + клиентский Round-Robin (`dns:///catalog-service:50051`).
- **Компромиссы:** Для полиглотных клиентов вместо клиентской балансировки лучше L7 Service Mesh (Envoy/Istio) ценой дополнительного хопа.

### Блок 4. Распределённые транзакции и сообщения

#### Вопрос 8. Dual-Write и Leased Outbox с `SKIP LOCKED`

- **Суть:** Событие пишется в `outbox_messages` (таблица исходящих сообщений (Outbox) — почтовая метафора Outbox/Inbox сразу задаёт направление потока и гарантию доставки) в той же ACID-транзакции, что и бизнес-данные.
- **Механика:** Параллельные воркеры берут пачки через `FOR UPDATE SKIP LOCKED` с арендой (`lease_until` (идентификатор/срок временной аренды — суффикс _until чётко задаёт верхнюю границу времени владения пачкой)), отправляют в брокер вне транзакции и отмечают `Sent`.
- **Компромиссы:** Доставка `At-Least-Once` — потребители обязаны быть идемпотентными.

#### Вопрос 9. Transactional Inbox vs `Idempotency-Key` в HTTP

- **Суть:** `Idempotency-Key` (ключ идемпотентности — защищает от дублей при ретраях; суффикс _v2 в fingerprint_v2 позволяет бесшовно мигрировать алгоритм хеширования) защищает синхронный REST API и возвращает сохранённый HTTP-ответ (плюс проверяет HMAC тела → `422` при подмене); `Inbox` (`PRIMARY KEY (message_id, consumer_name)`, `ON CONFLICT DO NOTHING`) гасит дубли брокера и шлёт `ACK`.
- **Компромиссы:** Обе таблицы требуют фоновой очистки (retention).

#### Вопрос 10. Зачем одновременно Kafka и RabbitMQ

- **Суть:** RabbitMQ — адресные команды с точечными retry и DLQ (оркестрация саги MassTransit); Kafka — неизменяемый лог событий с replay для независимых групп (PostgreSQL-витрина, OpenSearch, DWH).
- **Компромиссы:** Удваиваются затраты на эксплуатацию и мониторинг двух кластеров.

### Блок 5. Базы данных и масштабирование

#### Вопрос 11. PostgreSQL: MVCC, `VACUUM` и bloat таблицы Outbox

- **Суть:** `UPDATE`/`DELETE` оставляют dead tuples; `VACUUM` помечает место в FSM, обновляет VM и защищает от XID Wraparound.
- **Кейс:** На 500 000 сообщений/сутки таблица `outbox_messages` раздулась с 300 МБ до 45 ГБ из-за `DELETE`. Перевод на дневное партиционирование (`PARTITION BY RANGE (created_at)`) и `DROP TABLE` снял bloat за 1 мс.
- **Компромиссы:** `VACUUM FULL` запрещён под нагрузкой из-за `AccessExclusiveLock`.

#### Вопрос 12. MongoDB, WiredTiger и выбор Shard Key

- **Суть:** MongoDB оптимальна для полиморфных карточек (до 80 уникальных характеристик техники) без EAV и `JOIN`; WiredTiger даёт Document-Level Locking.
- **Ловушка Shard Key:** монотонный ключ (`created_at`, `ObjectId`) отправляет 100% вставок на один последний шард; для равномерной записи используют `Hashed Sharding` ценой Scatter-Gather на диапазонных запросах. Лимит документа — 16 МБ.

### Блок 6. Отказоустойчивость и Observability

#### Вопрос 13. Circuit Breaker, Bulkhead и зависание Half-Open

- **Суть:** Bulkhead (`SemaphoreSlim`) ограничивает параллелизм к медленной зависимости; Circuit Breaker размыкает цепь (`503`) при превышении доли ошибок.
- **Баг Half-Open:** если клиент отменил пробный запрос раньше ответа зависимости, а политика проигнорировала отмену, проба может оставить контур в некорректном состоянии. Решение — внутренний таймаут попытки внутри breaker (2 с) и явная классификация исходов.
- **Компромиссы:** Fail-Fast жертвует частью запросов ради выживания системы; для мутаций слепые ретраи запрещены — сначала сверка статуса.

#### Вопрос 14. W3C `traceparent`, Loki и Cardinality Explosion в Prometheus

- **Суть:** `traceparent` (стандартный заголовок W3C для сквозного трейсинга — связывает HTTP, gRPC, SQL, RabbitMQ и Kafka в одно дерево в Tempo/Grafana) связывает HTTP/gRPC-спаны в Tempo и JSON-логи в Loki (через Derived Fields).
- **Правило кардинальности:** в Prometheus — только низкокардинальные лейблы (сервис, статус, причина); `trace_id`, `deal_id` (идентификатор сделки/брони — явное имя сущности перед Id предотвращает перепутывание двух Guid-параметров местами), `user_id` — строго в Loki и Tempo.
- **Компромиссы:** На высоком RPS применяют Tail-based Sampling (1% успешных, 100% ошибок и срабатываний Circuit Breaker).

---

## Часть 2. System Design: Deal & Asset Checkout Service (45–60 мин)

### Этап 1. Требования и SLO (0–8 мин)

- **Функциональные:** расчёт черновика сделки, эксклюзивный резерв актива (`1 VIN = 1 активная бронь`), подтверждение (Checkout) и списание/холд аванса, автоснятие брони через 24 часа.
- **Нефункциональные (SLO):**
  - **MAU:** 1 000 000 пользователей.
  - **Нагрузка:** чтение карточек и расчёт — до **5 000 RPS**; Checkout и бронь — в среднем 50 RPS, пик **500 RPS**.
  - **Latency:** `p95 ≤ 300 мс`, `p99 ≤ 800 мс` для Checkout.
  - **Availability:** `99.95%` (≤ 21 мин простоя в месяц).
  - **Consistency:** Strong Consistency для брони VIN и списания; Eventual Consistency для витрин, поиска и аналитики.

### Этап 2. Границы контекстов и модель данных (8–18 мин)

```text
                       [ API Gateway / BFF ]
                           │          │
         gRPC (Internal)   │          │  REST / HTTP (External)
       ┌───────────────────┘          └──────────────────┐
       ▼                                                 ▼
┌─────────────────────────┐                   ┌─────────────────────────┐
│  Catalog Service        │                   │  Deal Checkout Service  │
│  (Read Model, Specs)    │                   │  (Orchestrator, ACID)   │
│  Storage: MongoDB       │                   │  Storage: PostgreSQL    │
└─────────────────────────┘                   └───────────┬─────────────┘
                                                          │
                                     Kafka / RabbitMQ     ▼
                                   ┌──────────────────────────────┐
                                   │ Outbox / Saga Orchestration  │
                                   └──────────────┬───────────────┘
                                                  │
                      ┌───────────────────────────┴───────────────────────────┐
                      ▼                                                       ▼
          ┌─────────────────────────┐                             ┌─────────────────────────┐
          │  Payment Service        │                             │  Asset Inventory        │
          │  (Acquiring Gateway)    │                             │  (VIN Reservation)      │
          └─────────────────────────┘                             └─────────────────────────┘
```

Гарантия инварианта «1 VIN = 1 активная бронь» на уровне PostgreSQL:

```sql
CREATE TABLE asset_reservations (
    id UUID PRIMARY KEY,
    vin VARCHAR(17) NOT NULL,
    deal_id UUID NOT NULL,
    status VARCHAR(32) NOT NULL, -- 'Active', 'Released', 'Purchased'
    created_at TIMESTAMPTZ NOT NULL,
    expires_at TIMESTAMPTZ NOT NULL
);

CREATE UNIQUE INDEX uq_active_vin_reservation
ON asset_reservations (vin)
WHERE status = 'Active';
```

При конкурентной вставке второй поток получает `23505 Unique Violation`.

### Этап 3. Сквозной флоу Checkout: Outbox и Saga (18–32 мин)

```text
[ Client ]
    │ HTTP POST /api/v1/deals/{id}/checkout (Idempotency-Key: uuid)
    ▼
[ Deal API ]
    ├─► 1. Проверка Idempotency-Key в PostgreSQL
    ├─► 2. Короткая ACID-транзакция (3–5 мс):
    │      • deals.status = 'CheckoutInitiated'
    │      • outbox_messages: ReserveAssetCommand
    │      • idempotency_keys.status = 'Processing'
    ▼
[ Background Outbox Worker ]
    ├─► 3. FOR UPDATE SKIP LOCKED (пачка с арендой)
    └─► 4. Публикация команды в RabbitMQ
            │
            ▼
[ Asset Service ] ──► Бронь по индексу ──► AssetReservedEvent (RabbitMQ)
                                                  │
                                                  ▼
[ Deal Saga (MassTransit) ] ◄─────────────────────┘
    ├─► 5. Состояние AwaitingPayment
    └─► 6. AuthorizePaymentCommand ──► [ Payment Service ] ──► PaymentAuthorizedEvent
                                                                       │
[ Deal Saga ] ◄────────────────────────────────────────────────────────┘
    ├─► 7. Статус сделки = 'Completed'
    └─► 8. Публикация в Apache Kafka: leasing.deal-events.v1 (DealConfirmed)
            ├─► Витрина доски договоров (PostgreSQL Read-Model)
            ├─► Поисковый индекс (OpenSearch)
            └─► Аналитический DWH / BI
```

При отказе платежа сага отправляет компенсирующую команду `ReleaseAssetReservationCommand`, сервис активов переводит бронь в `Released` (освобождена / разблокирована — причастие прошедшего времени от release), сделка переходит в `FailedPayment` (завершён — терминальный статус конечного автомата, из которого дальнейшие переходы закрыты).

### Этап 4. Проверка на прочность: 3 аварийных сценария (32–42 мин)

1. **Платёжный шлюз отвечает по 25 секунд:**
   - **Bulkhead (`SemaphoreSlim` на 20 слотов)** отсекает 21-й запрос сразу, защищая ThreadPool.
   - **Circuit Breaker (Polly v8)** при > 50% ошибок за 30 с размыкает цепь (`503`), с собственным внутренним таймаутом попытки (2 с) против залипания Half-Open.
2. **Failover PostgreSQL на 15 секунд:**
   - Проверка БД вынесена строго в `readinessProbe` (не в `livenessProbe` (проба живости процесса в Kubernetes — при её провале под убивают и перезапускают, поэтому БД проверяют только в readinessProbe)!) — поды временно снимаются с трафика, но не уходят в `CrashLoopBackOff`.
   - Консьюмеры брокера ловят `NpgsqlException`, не отправляют `ACK`, и брокер повторяет доставку с backoff.
3. **Клиент закрыл браузер на этапе оплаты:**
   - В `asset_reservations` задано `expires_at = NOW() + INTERVAL '24 hours'`; таймер MassTransit (Quartz / Delayed Exchange) через 24 часа генерирует `ReservationExpired` (событие «срок брони истёк» — доменные события всегда формулируются как факт в прошедшем времени (Что + Что случилось)) и переводит бронь в `Released`.

### Этап 5. Сквозная наблюдаемость (42–48 мин)

- **W3C `traceparent`** пробрасывается через `ActivitySource` во все HTTP, gRPC, RabbitMQ и Kafka вызовы.
- **Loki + Derived Fields → Tempo:** по клику на `trace_id` в JSON-логе инженер видит полную диаграмму прохождения `deal_id = 77123`.
- **Prometheus:** строго низкокардинальные метрики (`checkout_requests_total{status, payment_provider}`) без `deal_id`/`vin`.

### Этап 6. Архитектурные компромиссы (48–50 мин)

- **Сложность кода vs надёжность:** Outbox и сага сложнее монолитного вызова, но исключают потерю событий и овербукинг.
- **Eventual consistency витрин:** задержка обновления дашборда 100–300 мс ради изоляции транзакционной БД от чтений.
- **Два брокера (RabbitMQ + Kafka):** выше стоимость эксплуатации, зато каждый брокер решает свою задачу (точечные команды саги vs масштабируемый replay-лог событий).

---

## Как это выглядит в БД в момент Checkout (пример строк)

Связанное состояние трёх таблиц PostgreSQL для сделки `LS-2026-0412` (Этапы 2–3 System Design):

| Таблица | Ключ | Доменные поля | Технические поля |
| --- | --- | --- | --- |
| `deals` | `7c1a…01` | `LS-2026-0412` · ООО «ТрансЛогистик» · 9 450 000 ₽ | `status = 'CheckoutInitiated'`, `version = 4` |
| `asset_reservations` | `r-901` | `vin = 'XWE12345678900412'` · `deal_id = 7c1a…01` | `status = 'Active'`, `expires_at = '+24h'` |
| `outbox_messages` | `ob-901` | `ReserveAssetCommand` · `LS-2026-0412` | `status = 'Processing'`, `lease_until = '+30s'` |

## Код в проекте ProductsFlow

- [`backend/services/Order/src/Core/ProductsFlow.Order.Application/Checkout/CheckoutCommandHandler.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Core/ProductsFlow.Order.Application/Checkout/CheckoutCommandHandler.cs) — полный референс 3-фазного Checkout из System Design раунда.
- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/OrderSagaStateMachine.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/OrderSagaStateMachine.cs) — оркестрация саги с компенсациями и таймаутами.
- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Timeouts/OrderSagaTimeoutDispatcher.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Timeouts/OrderSagaTimeoutDispatcher.cs) — обработка истёкших броней и таймаутов, если пользователь бросил оплату.
- [`backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OrderSagaOutboxIntegrationTests.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OrderSagaOutboxIntegrationTests.cs) — сквозной интеграционный тест связки Checkout + Outbox + Saga.
- [`backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.ReadModel.MongoDb/MongoInventoryReadModelStore.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.ReadModel.MongoDb/MongoInventoryReadModelStore.cs) — Polyglot Read-Model на MongoDB рядом с транзакционным PostgreSQL.

## Развёрнутый рассказ для интервью (~5 минут)

> **1. Каркас ответа на любом раунде (~1 мин).**
> «На техническом и System Design интервью я всегда держу единую структуру: **Суть и ограничения → Механика под капотом → Реальный кейс → Компромиссы и отказ узла**. Вместо того чтобы сразу рисовать микросервисы, начинаю с цифр (RPS, соотношение чтений/записей, размер данных, SLO и инварианты бизнеса: например, «1 VIN = 1 активный резерв», нулевые потери платежей и устойчивость к двойному клику)».
>
> **2. Слой .NET Runtime и защита периметра (~1 мин).**
> «На уровне .NET-сервисов опираюсь на проверенные инженерные инварианты: в Kubernetes работает Server GC с DATAS против `OOMKill 137`, на горячем парсинге — `ReadOnlySpan` и `ArrayPool` (пул массивов — методы Rent/Return (арендовать/вернуть) напоминают, что буфер чужой и его обязан вернуть владелец в finally), везде сквозной `async/await` без `.Result` (против ThreadPool Starvation), для асинхронных критических секций — `SemaphoreSlim` с `WaitAsync` до `try`, а на периметре — строгий порядок `UseForwardedHeaders(KnownNetworks, ForwardLimit=1)` → `UseRateLimiter()` → Bulkhead → Circuit Breaker с внутренним таймаутом попытки».
>
> **3. Данные: Polyglot Persistence и инвариант брони (~1 мин).**
> «Хранилища выбираем по паттерну нагрузки: полиморфный каталог техники и денормализованные витрины удобно держать в MongoDB (`MongoInventoryReadModelStore.cs`) и OpenSearch, а транзакционное ядро сделок, платежей и резервов — в PostgreSQL. Инвариант «никакого овербукинга» обеспечивается не распределённым замком в Redis, а физически в БД владельца активов через частичный уникальный индекс `UNIQUE (vin) WHERE status = 'Active'`, а горячий Outbox защищён от bloat дневным партиционированием».
>
> **4. Сквозной Checkout: Outbox + RabbitMQ Saga + Kafka (~1 мин).**
> «При `POST /checkout` (`CheckoutCommandHandler.cs`) мы проверяем `Idempotency-Key`, выносим сетевые запросы цен наружу и за 3–5 мс коммитим в одной ACID-транзакции статус сделки и запись в `outbox_messages`. Воркер забирает пачку через `FOR UPDATE SKIP LOCKED` с `lease_id` и шлёт команду в RabbitMQ; дальше `OrderSagaStateMachine.cs` ведёт процесс `Резерв VIN → Оплата → [Pivot] → Выдача`. До Pivot отказы компенсируются, брошенные оплаты закрывает 24-часовой таймер (`OrderSagaTimeoutDispatcher.cs`), а финальные доменные события уходят в Apache Kafka для независимых витрин, поиска и DWH».
>
> **5. Проверка на прочность: 3 сбоя и Observability (~1 мин).**
> «В конце System Design я сам прогоняю архитектуру по трём авариям: 1) платёжный шлюз завис на 25 с → спасают Bulkhead (20 слотов) и Circuit Breaker (2 с таймаут попытки); 2) failover PostgreSQL на 15 с → БД проверяется только в `readinessProbe` (проба готовности в Kubernetes — при её провале под временно снимают с трафика без перезапуска контейнера), никогда в `livenessProbe`, а консьюмеры без `ACK` повторяют доставку после восстановления; 3) инцидент в проде → сквозной W3C `traceparent` связывает алерт в Prometheus, JSON-лог в Loki и водопад спанов в Tempo, а все компромиссы (сложность саги, eventual consistency витрин, два брокера) я честно проговариваю сам, не дожидаясь каверзных вопросов».

## Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| «2 брокера: RabbitMQ и Kafka» | «А если команда из 4 человек — не слишком ли тяжело поддерживать и RabbitMQ, и Kafka?» | Честный компромисс! На маленькой команде на старте можно оставить **один** брокер (либо RabbitMQ, либо Kafka, либо вообще Postgres Outbox + MassTransit), а второй добавить только при реальном росте числа независимых аналитических потребителей. |
| «Таймер 24 часа на бронь» | «Что если в БД накопилось 500 000 активных таймеров — не ляжет ли MassTransit/Quartz?» | Храним `expires_at` с частичным индексом `WHERE status = 'Active'`, а фоновый воркер (`OrderSagaTimeoutWorker`) пачками через `FOR UPDATE SKIP LOCKED` истекает просроченные брони без тысяч отложенных сообщений в памяти брокера. |
| «Failover PostgreSQL 15 с» | «А что произойдёт с активными транзакциями и пулом Npgsql во время переключения Primary?» | Старые соединения получат сетевой разрыв (`NpgsqlException`), транзакции в полёте откатятся, клиент повторит запрос с тем же `Idempotency-Key`, а `Npgsql` переподключится к новому Primary после смены DNS/VIP. |
| «Сначала уточню цифры» | «Какой объём трафика на самом деле требует микросервисов, а когда хватит модульного монолита?» | До ~500–1000 RPS и 1–2 команд модульный монолит с чёткими границами схем и Outbox часто быстрее в разработке и дешевле в эксплуатации; микросервисы оправданы разным профилем нагрузки, независимыми релизами и организационным масштабом команд. |
| «Eventual Consistency витрины» | «Менеджер подтвердил сделку, обновил страницу через 100 мс и всё ещё видит статус `Draft` — как исправить?» | Паттерн **Read-Your-Own-Writes**: возвращаем новое состояние и `version` в ответе Checkout для оптимистического обновления UI, плюс подписываем клиента на WebSocket-уведомление об обновлении проекции. |
