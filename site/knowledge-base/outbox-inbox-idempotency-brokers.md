# Сообщения и надёжность: Kafka vs RabbitMQ, Leased Outbox (`SKIP LOCKED`), Inbox и `Idempotency-Key`

Конспект по архитектуре надёжной доставки в распределённых системах на .NET: зачем в одном проекте используют RabbitMQ и Apache Kafka, настройка ручного коммита offset и защита от Poison Pill в Kafka, пошаговая реализация Leased Outbox с `FOR UPDATE SKIP LOCKED`, Transactional Inbox и сравнение Inbox с `Idempotency-Key` на HTTP-периметре.

## 1. Apache Kafka vs RabbitMQ: зачем оба брокера вместе

**Суть.** **RabbitMQ** — «умный брокер, простой консьюмер» (Message Queue): маршрутизирует адресные команды через `Exchange → Binding → Queue`, поддерживает точечные повторы/DLQ и удаляет сообщение после `Consumer ACK`. **Apache Kafka** — «простой брокер, умный консьюмер» (Event Streaming): распределённый append-only лог с хранением на диске (retention), независимым чтением несколькими Consumer Groups и возможностью перечитать историю с нуля (replay).

| Критерий | RabbitMQ (очереди команд + MassTransit Saga) | Apache Kafka (поток событий) |
| --- | --- | --- |
| Семантика | Команда («Сделай X»): приватная, одному исполнителю. | Событие / Факт («X произошло»): публичное, для множества подписчиков. |
| Маршрутизация | Гибкая: `Exchange → Binding → Queue` (Direct, Topic, Fanout, Headers). | Фиксированная: публикация в `Topic`, партиционирование по ключу (`DealId`). |
| Жизненный цикл | Удаляется из очереди сразу после `Consumer ACK`. | Сохраняется в логе на срок `retention`, независимо от прочтения. |
| Повторное чтение (Replay) | Отсутствует: новый сервис не прочитает старую историю. | Нативный `offset replay` — можно пересобрать проекцию с нуля. |
| Порядок сообщений | Внутри очереди, но нарушается при requeue/retry. | Строго гарантирован внутри одной партиции (ключ агрегата `DealId`). |
| Обработка сбоев | Из коробки: точечный Retry (backoff + jitter) и DLQ (`_error`) без остановки очереди. | Битое сообщение блокирует партицию, пока не уведено в Dead Letter Topic (DLT). |

### Применение в лизинговой ERP и компромисс

- **RabbitMQ + MassTransit:** оркестрация команд саги (`ReserveAssetCommand`, `ReleaseAssetReservationCommand`), точечные ретраи и изоляция poison pills в DLQ.
- **Apache Kafka:** публичный поток фактов `leasing.deal-events.v1` (`DealInitiated`, `DealConfirmed`, `AssetAssigned`) для независимых групп: витрина доски договоров (PostgreSQL), поиск (OpenSearch), аналитика / Power BI.
- **Компромисс:** два брокера удваивают эксплуатационные расходы (мониторинг Kafka lag + очереди/DLQ RabbitMQ). В небольшой системе оправдано ограничиться одним RabbitMQ.

## 2. Ручной коммит Offset и Poison Pill в Apache Kafka

**Суть.** При `EnableAutoCommit = true` драйвер фиксирует смещение по таймеру, даже если запись в БД ещё не завершилась — при падении пода события теряются (`at-most-once`). Отключение автокоммита и коммит строго после записи в БД переводит систему в контролируемый `at-least-once`.

### Конфигурация и цикл обработки (`Confluent.Kafka`)

```csharp
var config = new ConsumerConfig
{
    BootstrapServers = "kafka:9092",
    GroupId = "deal-projection-group",
    EnableAutoCommit = false,
    AutoOffsetReset = AutoOffsetReset.Earliest,
    EnableAutoOffsetStore = false
};

using var consumer = new ConsumerBuilder<string, string>(config).Build();
consumer.Subscribe("leasing.deal-events.v1");

try
{
    while (!cancellationToken.IsCancellationRequested)
    {
        var consumeResult = consumer.Consume(cancellationToken);
        if (consumeResult == null) continue;

        // 1. Сначала применяем проекцию в БД
        await UpdateDealProjectionAsync(consumeResult.Message.Value, cancellationToken);

        // 2. Затем коммитим offset (consumeResult.Offset + 1)
        consumer.Commit(consumeResult);
    }
}
catch (OperationCanceledException)
{
    consumer.Close();
}
```

### Идемпотентная проекция, Poison Pill и ребалансировка

- **Защита от дубля при падении между БД и `Commit()`:** монотонный контроль версий события:

```sql
UPDATE deal_projections
SET status = @status, version = @eventVersion, updated_at = NOW()
WHERE deal_id = @dealId AND version < @eventVersion;
```

- **Пакетный коммит:** для высокого throughput коммитят раз в `N` сообщений или по таймеру, плюс обязательно в `SetPartitionsRevokedHandler` перед ребалансировкой.
- **Poison Pill:** ошибки десериализации (`ConsumeException`) ловятся, сообщение с заголовком причины отправляется в **Dead Letter Topic (DLT)**, после чего оффсет битой записи принудительно коммитится (`consumer.Commit(ex.ConsumerRecord)`), чтобы не блокировать партицию.
- **`CommitFailedException`:** если обработка батча превысила `max.poll.interval.ms` (по умолчанию 5 мин), координатор выгоняет консьюмер из группы — тяжёлые батчи нужно дробить на чанки.

## 3. Leased Outbox с `FOR UPDATE SKIP LOCKED` в PostgreSQL

**Суть.** Решает проблему **Dual-Write** (невозможно атомарно записать в БД и отправить в брокер без 2PC). Бизнес-сущность и запись события фиксируются в одной локальной SQL-транзакции, а несколько параллельных воркеров разбирают очередь пачками без взаимных блокировок, публикуют в брокер **вне SQL-транзакции** и закрывают строки с проверкой `lease_id` (fencing token).

### Схема таблицы и частичный индекс

```sql
CREATE TABLE outbox_messages (
    id UUID PRIMARY KEY,
    event_type VARCHAR(128) NOT NULL,
    payload JSONB NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    status VARCHAR(32) NOT NULL DEFAULT 'Pending', -- 'Pending', 'Processing', 'Sent', 'Failed'
    lease_id UUID NULL,
    lease_expires_at TIMESTAMPTZ NULL,
    retry_count INT NOT NULL DEFAULT 0,
    processed_at TIMESTAMPTZ NULL
);

CREATE INDEX ix_outbox_pending_leased
ON outbox_messages (created_at ASC)
WHERE status = 'Pending' OR status = 'Processing';
```

### 4 шага работы воркера

1. **Атомарная запись:** договор и команда в `outbox_messages` сохраняются в одной короткой транзакции.
2. **Конкурентный захват пачки (`FOR UPDATE SKIP LOCKED`):**

```sql
WITH available_batch AS (
    SELECT id
    FROM outbox_messages
    WHERE status = 'Pending'
       OR (status = 'Processing' AND lease_expires_at < NOW()) -- перехват зависших
    ORDER BY created_at ASC
    LIMIT 50
    FOR UPDATE SKIP LOCKED
)
UPDATE outbox_messages o
SET status = 'Processing',
    lease_id = @currentWorkerLeaseId,
    lease_expires_at = NOW() + INTERVAL '15 seconds',
    retry_count = retry_count + 1
FROM available_batch b
WHERE o.id = b.id
RETURNING o.id, o.event_type, o.payload;
```

   `SKIP LOCKED` позволяет репликам воркера мгновенно пропускать занятые строки без ожидания, а `lease_expires_at` автоматически возвращает пачку в работу при смерти воркера.

3. **Публикация в брокер вне SQL-транзакции:** соединение с PostgreSQL освобождено до сетевого I/O в RabbitMQ/Kafka.
4. **Пакетное закрытие с fencing token:**

```sql
UPDATE outbox_messages
SET status = 'Sent',
    processed_at = NOW(),
    lease_id = NULL,
    lease_expires_at = NULL
WHERE id = ANY(@processedIds)
  AND lease_id = @currentWorkerLeaseId; -- защита от гонки после GC-паузы
```

### Компромиссы Outbox

- **Polling vs Debezium CDC:** SQL-polling проще в эксплуатации при допустимом лаге 50–200 мс (не нужен Kafka Connect и мониторинг replication slot).
- **Строго At-Least-Once:** при падении между публикацией и шагом 4 событие уйдёт повторно — обязателен идемпотентный потребитель.
- **Table Bloat:** требуется тюнинг `autovacuum`, фоновая очистка или партиционирование по дням с `DROP TABLE`.

## 4. Transactional Inbox и сравнение с `Idempotency-Key` в REST API

**Суть.** **Transactional Inbox** — зеркальная половина Outbox на стороне потребителя: `message_id` сохраняется в таблице `inbox_messages` в той же локальной транзакции, что и бизнес-эффект, обеспечивая **Effectively-Once** поверх `at-least-once`.

### Схема и оптимистичный `INSERT` без лишнего `SELECT`

```sql
CREATE TABLE inbox_messages (
    message_id UUID NOT NULL,
    consumer_name VARCHAR(128) NOT NULL,
    received_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    processed_at TIMESTAMPTZ NULL,
    PRIMARY KEY (message_id, consumer_name)
);
```

```csharp
await using var tx = await dbContext.Database.BeginTransactionAsync(ct);

var rowsAffected = await dbContext.Database.ExecuteSqlRawAsync(@"
    INSERT INTO inbox_messages (message_id, consumer_name, received_at)
    VALUES (@msgId, @consumer, NOW())
    ON CONFLICT (message_id, consumer_name) DO NOTHING;",
    msgIdParam, consumerParam, ct);

if (rowsAffected == 0)
{
    await tx.RollbackAsync(ct);
    await consumerContext.Ack(); // дубликат — убираем из очереди
    return;
}

await ApplyBusinessEffectAsync(eventPayload, ct);

await dbContext.Database.ExecuteSqlRawAsync(@"
    UPDATE inbox_messages
    SET processed_at = NOW()
    WHERE message_id = @msgId AND consumer_name = @consumer;",
    msgIdParam, consumerParam, ct);

await tx.CommitAsync(ct);
await consumerContext.Ack(); // ACK строго ПОСЛЕ коммита БД
```

- При одновременной гонке двух реплик побеждает первая; вторая получает `rowsAffected == 0` и безопасно откатывается.
- При падении воркера до `CommitAsync` откатываются и бизнес-эффект, и строка Inbox; сообщение без ACK возвращается в очередь.

### В чём разница между `Idempotency-Key` (REST API) и `Inbox` (брокер)

| Критерий | `Idempotency-Key` (HTTP REST API) | `Inbox` (Consumer брокера) |
| --- | --- | --- |
| Среда и протокол | Синхронный HTTP/1.1 / HTTP/2 (`Клиент → BFF / API`). | Асинхронный брокер (RabbitMQ / Kafka). |
| Инициатор повтора | Двойной клик пользователя, ретрай мобильного клиента или прокси. | Брокер или Outbox-воркер из-за потери ACK или сетевого сбоя. |
| Что хранится в БД | `idempotency_key`, HMAC-отпечаток тела, статус (`Processing`/`Completed`), HTTP-код и JSON-ответ. | `message_id`, `consumer_name`, `received_at`, `processed_at`. |
| Реакция на дубль | Возврат сохранённого HTTP-ответа (`200`/`202`), `409` если `Processing`, `422` если изменилось тело. | Подавление бизнес-логики, откат транзакции и отправка `ACK` в брокер. |
| Проверка подмены payload | Обязательна сверка HMAC/SHA-256 тела запроса. | Не требуется: у сообщения в брокере неизменяемый `message_id` и payload. |
| Окно хранения (TTL) | Короткое (обычно 24–48 ч или по окну клиентских повторов). | Длиннее (7–14 дней, с учётом retry и восстановления DLQ). |

## 5. Как это выглядит в БД (пример строк)

Таблица `outbox_messages` (PostgreSQL — Leased Outbox с арендой воркера):

| id | event_type | deal_no | status | lease_id | lease_expires_at | retry_count |
| --- | --- | --- | --- | --- | --- | --- |
| `ob-901` | `ReserveAssetCommand` | LS-2026-0412 | `Processing` | `wrk-a17c` | `2026-12-02 10:15:15Z` | `1` |
| `ob-902` | `DealConfirmedEvent` | LS-2026-0410 | `Sent` | `NULL` | `NULL` | `1` |
| `ob-903` | `ReserveAssetCommand` | LS-2026-0413 | `Pending` | `NULL` | `NULL` | `0` |

Таблица `inbox_messages` (дедупликация на стороне потребителя) и `idempotency_keys` (HTTP REST периметр):

| Таблица | Ключ | Контекст / домен | Технический статус / отпечаток | processed_at |
| --- | --- | --- | --- | --- |
| `inbox_messages` | `msg-4410` + `asset-reserver` | LS-2026-0412 · `XWE…412` | Вставлено (`ON CONFLICT DO NOTHING`) | `2026-12-02 10:15:02Z` |
| `idempotency_keys` | `idem-8f31…9a` | LS-2026-0412 · 9 450 000 ₽ | `Completed` · `HTTP 202` · `hmac: 9a4f…` | `2026-12-02 10:15:01Z` |

## Краткий пересказ-ответ для интервью

> «**RabbitMQ** и **Kafka** решают разные задачи: RabbitMQ нужен для приватных команд саги с точечным retry и DLQ (удаляет сообщение после `ACK`), а Kafka — для публичного потока событий с хранением и `replay` для независимых Consumer Groups (доска, поиск, аналитика); в Kafka мы выключаем `EnableAutoCommit`, коммитим offset вручную строго после записи проекции и защищаемся от дублей версией события, а poison pills уводим в DLT. Проблему Dual-Write закрывает **Leased Outbox**: пишем сделку и событие в одной транзакции, воркеры берут пачки через `FOR UPDATE SKIP LOCKED` с `lease_id`, публикуют вне транзакции БД и закрывают строки с fencing-проверкой `lease_id`. Поскольку доставка `at-least-once`, на стороне консьюмера стоит **Transactional Inbox** (`ON CONFLICT DO NOTHING` в одной транзакции с эффектом), а на внешнем REST API — **`Idempotency-Key`** с HMAC-отпечатком тела и возвратом сохранённого HTTP-ответа».
