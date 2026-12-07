# Полные сценарии собеседований: 14 технических вопросов + System Design (Checkout Service)

Два сквозных сценария собеседований уровня Senior .NET и Solutions Architect в формате живого диалога по формуле: суть, механика, практический кейс и компромиссы.

---

## Часть 1. Техническое собеседование (14 вопросов · 6 блоков)

### Блок 1. Рантайм CLR, управление памятью и сборка мусора

#### Вопрос 1. `.NET Core` vs `.NET Framework` и эволюция GC (DATAS)

- **Суть.** Современный .NET (CoreCLR) работает кроссплатформенно, резко снижает аллокации, использует векторизацию и гибкий GC для контейнеров.
- **Механика.** Классический Server GC создаёт отдельную кучу и поток GC на каждое логическое ядро. В Kubernetes (например, 16 vCPU и 2 ГБ RAM) это дробит память и приближает `OOMKilled` (убит ядром Linux за превышение лимита RAM с кодом 137: graceful shutdown и `finally` не успевают выполниться). С .NET 8 появился **DATAS** (Dynamic Adaptation to Application Sizes), который динамически подстраивает число активных куч и размер поколений под реальный объём живых данных.
- **Кейс.** После контейнеризации лизингового бэкенда на 8 vCPU базовое потребление памяти на Server GC составляло 1.5 ГБ на холостом ходу. Включение DATAS снизило его до ~380 МБ при сохранении throughput на пиках.
- **Компромиссы.** DATAS может запускать чуть больше коротких сборок в переходные периоды. На выделенных монопольных нодах классический Server GC иногда даёт чуть выше пиковый throughput.

#### Вопрос 2. `Span<T>`, `Memory<T>`, LOH и POH

- **Суть.** `Span<T>` и `ReadOnlySpan<T>` (срез памяти только для чтения без копирования: Span означает «окно» поверх существующего буфера без новых аллокаций в куче) представляют собой `ref struct` для работы с непрерывной памятью без копирования, а `Memory<T>` служит безопасной обёрткой для передачи через `await`.
- **Механика.** `Span<T>` живёт строго на стеке (`ref byte` и `int length`) и не боксится. **LOH** хранит объекты от 85 000 байт, собирается в Gen2 и по умолчанию не уплотняется. **POH** изолирует закреплённые (pinned) массивы для сокетов и нативного I/O, позволяя сборщику спокойно дефрагментировать Gen0-Gen2.
- **Кейс.** Замена `string.Substring()` на `ReadOnlySpan<char>` и `Utf8JsonReader` в парсере прайсов поставщиков убрала паузы GC до 400 мс и ускорила обработку прайса с 12 с до 1.8 с.
- **Компромиссы.** `Span<T>` нельзя хранить в полях классов, захватывать в лямбдах и держать через `await`. В таких местах применяют `Memory<T>` и `ArrayPool<T>.Shared` с обязательным `Return` в `finally`.

### Блок 2. Асинхронность и многопоточность

#### Вопрос 3. Анатомия `async`/`await` и `Task` vs `ValueTask`

- **Суть.** Компилятор разворачивает `async`/`await` в структуру `IAsyncStateMachine`. `Task` выделяется в куче, а `ValueTask` (задача-структура: приставка Value предупреждает, что это struct, который нельзя await'ить дважды, зато он экономит аллокацию на быстром синхронном пути) избегает аллокации на синхронном Fast-Path.
- **Механика.** Перед приостановкой машина состояний проверяет `awaiter.IsCompleted`. При `true` код сразу забирает результат без переключения и аллокации. При `false` рантайм сохраняет состояние в куче и регистрирует `MoveNext` через `AwaitUnsafeOnCompleted`.
- **Кейс.** В репозитории кэша с 95% попаданий переход с `Task<Product>` на `ValueTask<Product>` убрал сотни тысяч аллокаций `Task` в Gen0.
- **Компромиссы.** `ValueTask` нельзя `await`-ить дважды и нельзя передавать напрямую в `Task.WhenAll` без `.AsTask()`. К тому же структура крупнее обычной ссылки на стеке.

#### Вопрос 4. Sync-over-Async и ThreadPool Starvation

- **Суть.** Блокировка потоков пула вызовами `.Result` или `.Wait()` вызывает голодание ThreadPool и роняет сервис при почти пустом CPU.
- **Механика.** Операции I/O выполняет ядро ОС (IOCP или epoll), но продолжение после `await` требует свободный поток из ThreadPool. Когда все потоки стоят на `.Result`, алгоритм Hill Climbing добавляет лишь 1-2 потока за 500 мс, и очередь запросов взрывается.
- **Кейс.** В legacy-контроллере вызов `.GetScoreAsync().Result` работал на 5 пользователях, но при 300 RPS уронил сервис за 4 секунды (CPU 8%, ~1000 потоков в дампе, p99 улетел в бесконечность).
- **Компромиссы.** Асинхронность должна быть сквозной. Строго синхронные зависимости изолируют через `Channel<T>` и выделенные воркеры.

#### Вопрос 5. Почему нельзя `await` внутри `lock` (`SemaphoreSlim`)

- **Суть.** `lock` (`Monitor.Enter` и `Monitor.Exit`) привязан к конкретному потоку ОС (`Thread Affinity`), а продолжение после `await` может выполниться на другом потоке и бросить `SynchronizationLockException` (компилятор сразу запрещает это ошибкой `CS1996`). Асинхронную критическую секцию строят на `SemaphoreSlim(1, 1)`.
- **Кейс.** В паттерне Single-Flight при Cache Miss первый поток идёт в PostgreSQL под `await _semaphore.WaitAsync(callerCt)`, а остальные ждут результат.
- **Компромиссы.** `SemaphoreSlim` (облегчённый семафор: суффикс Slim в .NET означает быструю управляемую реализацию внутри одного процесса с поддержкой `WaitAsync`) не реентерабелен. Вызов `WaitAsync` (асинхронно дождаться семафора или задачи с личным `CancellationToken`: в отличие от синхронного `.Wait()`, не блокирует поток) обязан стоять строго до `try`, чтобы отмена не вызвала лишний `Release()`.

### Блок 3. Архитектура, агрегаты и периметр API

#### Вопрос 6. DDD: границы агрегатов (Сделка vs Резерв)

- **Суть.** Агрегат задаёт границу одной локальной ACID-транзакции. Всё, что допускает согласование с задержкой, выносят в отдельный агрегат.
- **Кейс.** Мы разделили `Deal` (условия, график) и `AssetReservation` (`1 VIN = 1 активная бронь`), чтобы правки черновика не блокировали таблицу активов.
- **Компромиссы.** Между агрегатами требуются асинхронные саги и компенсирующие команды вроде `ReleaseAssetReservation` (освободить резервирование актива: от глагола release «высвобождать/снимать блокировку» + asset «актив/средство» + reservation «бронь/резерв»).

#### Вопрос 7. `ForwardedHeaders` до `RateLimiter` и gRPC в Kubernetes

- **Суть.** `UseForwardedHeaders` (встроить в конвейер обработку прокси-заголовков: префикс `Use*` в ASP.NET Core зарезервирован строго за Middleware) обязан стоять до `UseRateLimiter`. Иначе лимитер видит IP Ingress (`10.244.0.1`) и блокирует всех пользователей разом.
- **gRPC в K8s.** Стандартный L4 `ClusterIP` приклеивает долгоживущее HTTP/2-соединение к одному Pod.
- **Кейс.** Вызовы из Deal в Catalog перевели на Headless Service (`clusterIP: None`) и клиентский Round-Robin (`dns:///catalog-service:50051`).
- **Компромиссы.** Для клиентов на разных языках вместо клиентской балансировки удобнее L7 Service Mesh (Envoy или Istio) ценой дополнительного сетевого хопа.

### Блок 4. Распределённые транзакции и сообщения

#### Вопрос 8. Dual-Write и Leased Outbox с `SKIP LOCKED`

- **Суть.** Сервис пишет событие в `outbox_messages` (таблица исходящих сообщений Outbox: почтовая метафора Outbox/Inbox сразу задаёт направление потока и гарантию доставки) в той же ACID-транзакции, где меняет бизнес-данные.
- **Механика.** Параллельные воркеры забирают пачки через `FOR UPDATE SKIP LOCKED` с арендой (`lease_until`, идентификатор и срок временной аренды: суффикс `_until` чётко задаёт верхнюю границу времени владения пачкой), отправляют в брокер вне транзакции и переводят строки в `Sent`.
- **Компромиссы.** Доставка работает в режиме `At-Least-Once`, поэтому все потребители обязаны быть идемпотентными.

#### Вопрос 9. Transactional Inbox vs `Idempotency-Key` в HTTP

- **Суть.** `Idempotency-Key` (ключ идемпотентности: защищает от дублей при ретраях, а суффикс `_v2` в `fingerprint_v2` позволяет бесшовно мигрировать алгоритм хеширования) защищает синхронный REST API, возвращает сохранённый HTTP-ответ и проверяет HMAC тела (отдавая `422` при подмене). Таблица `Inbox` (`PRIMARY KEY (message_id, consumer_name)` с `ON CONFLICT DO NOTHING`) гасит дубли брокера и шлёт `ACK`.
- **Компромиссы.** Обе таблицы требуют фоновой очистки (retention).

#### Вопрос 10. Зачем одновременно Kafka и RabbitMQ

- **Суть.** RabbitMQ обслуживает адресные команды с точечными retry и DLQ (оркестрация саги MassTransit). Kafka хранит неизменяемый лог событий с replay для независимых групп (PostgreSQL-витрина, OpenSearch, DWH).
- **Компромиссы.** Удваиваются затраты на эксплуатацию и мониторинг двух кластеров.

### Блок 5. Базы данных и масштабирование

#### Вопрос 11. PostgreSQL: MVCC, `VACUUM` и bloat таблицы Outbox

- **Суть.** `UPDATE` и `DELETE` оставляют dead tuples. `VACUUM` помечает освобождённое место в FSM, обновляет VM и защищает базу от XID Wraparound.
- **Кейс.** При 500 000 сообщений в сутки таблица `outbox_messages` раздулась с 300 МБ до 45 ГБ из-за `DELETE`. Перевод на дневное партиционирование (`PARTITION BY RANGE (created_at)`) и `DROP TABLE` убрал bloat за 1 мс.
- **Компромиссы.** `VACUUM FULL` запрещён под нагрузкой из-за эксклюзивной блокировки `AccessExclusiveLock`.

#### Вопрос 12. MongoDB, WiredTiger и выбор Shard Key

- **Суть.** MongoDB подходит для полиморфных карточек (до 80 уникальных характеристик техники) без EAV и `JOIN`. Движок WiredTiger обеспечивает Document-Level Locking.
- **Ловушка Shard Key.** Монотонный ключ (`created_at` или `ObjectId`) отправляет 100% вставок на один последний шард. Для равномерной записи применяют `Hashed Sharding` ценой Scatter-Gather на диапазонных запросах. Максимальный размер документа составляет 16 МБ.

### Блок 6. Отказоустойчивость и Observability

#### Вопрос 13. Circuit Breaker, Bulkhead и зависание Half-Open

- **Суть.** Bulkhead (`SemaphoreSlim`) ограничивает параллелизм к медленной зависимости, а Circuit Breaker размыкает цепь (`503`) при превышении доли ошибок.
- **Баг Half-Open.** Если клиент отменил пробный запрос раньше ответа зависимости, а политика проигнорировала отмену, проба оставляет контур в некорректном состоянии. Решение включает внутренний таймаут попытки внутри breaker (2 с) и явную классификацию исходов.
- **Компромиссы.** Fail-Fast жертвует частью запросов ради выживания системы. Для мутаций слепые ретраи запрещены: сначала выполняется сверка статуса.

#### Вопрос 14. W3C `traceparent`, Loki и Cardinality Explosion в Prometheus

- **Суть.** Заголовок `traceparent` (стандартный заголовок W3C для сквозного трейсинга: связывает HTTP, gRPC, SQL, RabbitMQ и Kafka в одно дерево в Tempo и Grafana) связывает HTTP и gRPC спаны в Tempo с JSON-логами в Loki через Derived Fields.
- **Правило кардинальности.** В Prometheus оставляют только низкокардинальные лейблы (сервис, статус, причина). Поля `trace_id`, `deal_id` (идентификатор сделки или брони: явное имя сущности перед Id предотвращает перепутывание двух Guid-параметров местами) и `user_id` живут строго в Loki и Tempo.
- **Компромиссы.** На высоком RPS включают Tail-based Sampling (1% успешных запросов, 100% ошибок и срабатываний Circuit Breaker).

---

## Часть 2. System Design: Deal & Asset Checkout Service (45-60 мин)

### Этап 1. Требования и SLO (0-8 мин)

- **Функциональные требования:** расчёт черновика сделки, эксклюзивный резерв актива (`1 VIN = 1 активная бронь`), подтверждение (Checkout) с холдом или списанием аванса, автоснятие брони через 24 часа.
- **Нефункциональные требования (SLO):**
  - MAU: 1 000 000 пользователей.
  - Нагрузка: чтение карточек и расчёт до **5 000 RPS**, Checkout и бронь в среднем 50 RPS с пиком **500 RPS**.
  - Latency: `p95 ≤ 300 мс` и `p99 ≤ 800 мс` для Checkout.
  - Availability: `99.95%` (не более 21 минуты простоя в месяц).
  - Consistency: Strong Consistency для брони VIN и списания, Eventual Consistency для витрин, поиска и аналитики.

### Этап 2. Границы контекстов и модель данных (8-18 мин)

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
-- Таблица броней активов в базе владельца (Asset Inventory).
CREATE TABLE asset_reservations (
    -- Уникальный идентификатор конкретной попытки бронирования.
    id UUID PRIMARY KEY,
    -- Идентификационный номер транспортного средства (строго 17 символов по ISO).
    vin VARCHAR(17) NOT NULL,
    -- Ссылка на сделку, инициировавшую бронь (нужна для компенсаций и аудита).
    deal_id UUID NOT NULL,
    -- Жизненный цикл брони: 'Active' (активна), 'Released' (снята), 'Purchased' (выкуплена).
    status VARCHAR(32) NOT NULL, -- 'Active', 'Released', 'Purchased'
    -- Время постановки брони в UTC.
    created_at TIMESTAMPTZ NOT NULL,
    -- Дедлайн 24-часового резерва, по которому фоновый воркер снимает брошенные сделки.
    expires_at TIMESTAMPTZ NOT NULL
);

-- Частичный уникальный индекс физически запрещает две активные брони на один VIN,
-- но позволяет свободно хранить историю снятых ('Released') броней по тому же VIN.
CREATE UNIQUE INDEX uq_active_vin_reservation
ON asset_reservations (vin)
WHERE status = 'Active';
```

При конкурентной вставке второй поток гарантированно получает ошибку PostgreSQL `23505 Unique Violation`.

> **Главная ошибка:** пытаться обеспечить инвариант «1 VIN = 1 активная бронь» распределённым замком в Redis вместо частичного уникального индекса в PostgreSQL. При паузе GC или сетевом разделении TTL замка в Redis истечёт раньше коммита, и два менеджера продадут одну машину дважды. Физический уникальный индекс в БД владельца остаётся единственным надёжным барьером.

### Этап 3. Сквозной флоу Checkout: Outbox и Saga (18-32 мин)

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

При отказе платежа сага отправляет компенсирующую команду `ReleaseAssetReservationCommand`. Сервис активов переводит бронь в `Released` (освобождена или разблокирована: причастие прошедшего времени от release), а сделка переходит в `FailedPayment` (ошибка оплаты: терминальный статус конечного автомата, из которого дальнейшие переходы закрыты).

### Этап 4. Проверка на прочность: 3 аварийных сценария (32-42 мин)

1. **Платёжный шлюз отвечает по 25 секунд.** Bulkhead (`SemaphoreSlim` на 20 слотов) сразу отсекает 21-й запрос и защищает ThreadPool. Circuit Breaker (Polly v8) при доле ошибок выше 50% за 30 с размыкает цепь (`503`) и держит собственный внутренний таймаут попытки 2 с против залипания Half-Open.
2. **Failover PostgreSQL на 15 секунд.** Проверка БД вынесена строго в `readinessProbe`, а не в `livenessProbe` (проба живости процесса в Kubernetes: при её провале под убивают и перезапускают, поэтому БД проверяют только в `readinessProbe`). Поды временно снимаются с трафика, но не уходят в `CrashLoopBackOff`. Консьюмеры брокера ловят `NpgsqlException`, не отправляют `ACK`, и брокер повторяет доставку с backoff.
3. **Клиент закрыл браузер на этапе оплаты.** В `asset_reservations` записано `expires_at = NOW() + INTERVAL '24 hours'`. Через 24 часа таймер MassTransit (Quartz или Delayed Exchange) генерирует `ReservationExpired` (событие «срок брони истёк»: доменные события всегда формулируются как факт в прошедшем времени) и переводит бронь в `Released`.

### Этап 5. Сквозная наблюдаемость (42-48 мин)

- Заголовок **W3C `traceparent`** пробрасывается через `ActivitySource` во все вызовы HTTP, gRPC, RabbitMQ и Kafka.
- Связка **Loki с Derived Fields и Tempo** позволяет по клику на `trace_id` в JSON-логе увидеть полную диаграмму прохождения `deal_id = 77123`.
- В **Prometheus** попадают строго низкокардинальные метрики (`checkout_requests_total{status, payment_provider}`) без `deal_id` и `vin`.

### Этап 6. Архитектурные компромиссы (48-50 мин)

- Outbox и сага сложнее монолитного вызова, но исключают потерю событий и овербукинг.
- Витрины обновляются с задержкой 100-300 мс (eventual consistency), зато транзакционная БД изолирована от чтений.
- Два брокера (RabbitMQ и Kafka) повышают стоимость эксплуатации, зато каждый решает свою задачу: точечные команды саги против масштабируемого replay-лога событий.

---

## Как это выглядит в БД в момент Checkout (пример строк)

Связанное состояние трёх таблиц PostgreSQL для сделки `LS-2026-0412` (Этапы 2-3 System Design):

| Таблица | Ключ | Доменные поля | Технические поля |
| --- | --- | --- | --- |
| `deals` | `7c1a…01` | `LS-2026-0412` · ООО «ТрансЛогистик» · 9 450 000 ₽ | `status = 'CheckoutInitiated'`, `version = 4` |
| `asset_reservations` | `r-901` | `vin = 'XWE12345678900412'` · `deal_id = 7c1a…01` | `status = 'Active'`, `expires_at = '+24h'` |
| `outbox_messages` | `ob-901` | `ReserveAssetCommand` · `LS-2026-0412` | `status = 'Processing'`, `lease_until = '+30s'` |

## Код в проекте ProductsFlow

- [`backend/services/Order/src/Core/ProductsFlow.Order.Application/Checkout/CheckoutCommandHandler.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Core/ProductsFlow.Order.Application/Checkout/CheckoutCommandHandler.cs): полный референс 3-фазного Checkout из System Design раунда.
- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/OrderSagaStateMachine.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/OrderSagaStateMachine.cs): оркестрация саги с компенсациями и таймаутами.
- [`backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Timeouts/OrderSagaTimeoutDispatcher.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/Timeouts/OrderSagaTimeoutDispatcher.cs): обработка истёкших броней и таймаутов, если пользователь бросил оплату.
- [`backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OrderSagaOutboxIntegrationTests.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/tests/ProductsFlow.Infrastructure.IntegrationTests/OrderSagaOutboxIntegrationTests.cs): сквозной интеграционный тест связки Checkout, Outbox и Saga.
- [`backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.ReadModel.MongoDb/MongoInventoryReadModelStore.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/services/Inventory/src/Infrastructure/ProductsFlow.Inventory.ReadModel.MongoDb/MongoInventoryReadModelStore.cs): Polyglot Read-Model на MongoDB рядом с транзакционным PostgreSQL.

## Развёрнутый рассказ для интервью (~5 минут)

> **1. Каркас ответа на любом раунде (~1 мин).**
> «На техническом и System Design интервью я держу единую структуру: суть и ограничения, механика под капотом, реальный кейс, компромиссы и отказ узла. Вместо того чтобы сразу рисовать микросервисы, я начинаю с цифр: RPS, соотношение чтений и записей, размер данных, SLO и бизнес-инварианты вроде «1 VIN = 1 активный резерв», нулевых потерь платежей и устойчивости к двойному клику».
>
> **2. Слой .NET Runtime и защита периметра (~1 мин).**
> «На уровне .NET-сервисов я опираюсь на проверенные правила. В Kubernetes работает Server GC с DATAS против `OOMKill 137`. На горячем парсинге использую `ReadOnlySpan` и `ArrayPool` (пул массивов: методы Rent и Return напоминают, что буфер чужой и его обязан вернуть владелец в `finally`). Везде сквозной `async/await` без `.Result` против ThreadPool Starvation, для асинхронных критических секций стоит `SemaphoreSlim` с `WaitAsync` до `try`. На периметре порядок строгий: `UseForwardedHeaders(KnownNetworks, ForwardLimit=1)`, затем `UseRateLimiter()`, Bulkhead и Circuit Breaker с внутренним таймаутом попытки».
>
> **3. Данные: Polyglot Persistence и инвариант брони (~1 мин).**
> «Хранилища выбираю по паттерну нагрузки. Полиморфный каталог техники и денормализованные витрины удобно держать в MongoDB (`MongoInventoryReadModelStore.cs`) и OpenSearch, а транзакционное ядро сделок, платежей и резервов живёт в PostgreSQL. Инвариант против овербукинга обеспечивает физический частичный уникальный индекс `UNIQUE (vin) WHERE status = 'Active'` в БД владельца активов, а не распределённый замок в Redis. Горячий Outbox от bloat защищает дневное партиционирование».
>
> **4. Сквозной Checkout: Outbox + RabbitMQ Saga + Kafka (~1 мин).**
> «При `POST /checkout` (`CheckoutCommandHandler.cs`) сервис проверяет `Idempotency-Key`, выносит сетевые запросы цен за пределы транзакции и за 3-5 мс коммитит статус сделки и запись в `outbox_messages` в одной ACID-транзакции. Воркер забирает пачку через `FOR UPDATE SKIP LOCKED` с `lease_id` и шлёт команду в RabbitMQ. Дальше `OrderSagaStateMachine.cs` ведёт шаги: резерв VIN, оплата, точка Pivot и выдача. До Pivot отказы компенсируются, брошенные оплаты закрывает 24-часовой таймер (`OrderSagaTimeoutDispatcher.cs`), а финальные доменные события уходят в Apache Kafka для независимых витрин, поиска и DWH».
>
> **5. Проверка на прочность: 3 сбоя и Observability (~1 мин).**
> «В конце System Design я сам прогоняю схему по трём авариям. Если платёжный шлюз завис на 25 с, срабатывают Bulkhead (20 слотов) и Circuit Breaker (2 с таймаут попытки). При failover PostgreSQL на 15 с проверка БД стоит только в `readinessProbe` (проба готовности в Kubernetes: при её провале под временно снимают с трафика без перезапуска контейнера), никогда в `livenessProbe`, а консьюмеры без `ACK` повторяют доставку после восстановления. При инциденте в проде сквозной W3C `traceparent` связывает алерт в Prometheus, JSON-лог в Loki и водопад спанов в Tempo. Все компромиссы (сложность саги, eventual consistency витрин, два брокера) я проговариваю сам».

## Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| «2 брокера: RabbitMQ и Kafka» | «А если команда из 4 человек: не слишком ли тяжело поддерживать и RabbitMQ, и Kafka?» | Честный компромисс. На старте в маленькой команде достаточно **одного** брокера (RabbitMQ, Kafka либо Postgres Outbox с MassTransit), а второй стоит добавлять только при реальном росте числа независимых аналитических потребителей. |
| «Таймер 24 часа на бронь» | «Что если в БД накопилось 500 000 активных таймеров: не ляжет ли MassTransit/Quartz?» | Храним `expires_at` с частичным индексом `WHERE status = 'Active'`, а фоновый воркер (`OrderSagaTimeoutWorker`) пачками через `FOR UPDATE SKIP LOCKED` закрывает просроченные брони без тысяч отложенных сообщений в памяти брокера. |
| «Failover PostgreSQL 15 с» | «А что произойдёт с активными транзакциями и пулом Npgsql во время переключения Primary?» | Старые соединения получат сетевой разрыв (`NpgsqlException`), транзакции в полёте откатятся, клиент повторит запрос с тем же `Idempotency-Key`, а `Npgsql` переподключится к новому Primary после смены DNS или VIP. |
| «Сначала уточню цифры» | «Какой объём трафика на самом деле требует микросервисов, а когда хватит модульного монолита?» | До ~500-1000 RPS и 1-2 команд модульный монолит с чёткими границами схем и Outbox обычно быстрее в разработке и дешевле в эксплуатации. Микросервисы оправданы разным профилем нагрузки, независимыми релизами и масштабом команд. |
| «Eventual Consistency витрины» | «Менеджер подтвердил сделку, обновил страницу через 100 мс и всё ещё видит статус `Draft`: как исправить?» | Применяем **Read-Your-Own-Writes**: возвращаем новое состояние и `version` в ответе Checkout для оптимистического обновления UI и подписываем клиента на WebSocket-уведомление об обновлении проекции. |
