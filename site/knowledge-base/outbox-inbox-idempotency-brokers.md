# Сообщения и надёжность: Kafka vs RabbitMQ, Leased Outbox (`SKIP LOCKED`), Inbox и `Idempotency-Key`

Конспект по архитектуре надёжной доставки в распределённых системах на .NET: зачем в одном проекте используют RabbitMQ и Apache Kafka, настройка ручного коммита offset и защита от Poison Pill в Kafka, пошаговая реализация Leased Outbox с `FOR UPDATE SKIP LOCKED`, Transactional Inbox и сравнение Inbox с `Idempotency-Key` (ключ идемпотентности — защищает от дублей при ретраях; суффикс _v2 в fingerprint_v2 позволяет бесшовно мигрировать алгоритм хеширования) на HTTP-периметре.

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

- **RabbitMQ + MassTransit:** оркестрация команд саги (`ReserveAssetCommand` (команда «зарезервировать актив» — глагол reserve «временно закрепить ресурс» + объект asset + суффикс Command), `ReleaseAssetReservationCommand` (освободить резервирование актива — от глагола release «высвобождать/снимать блокировку» + asset «актив/средство» + reservation «бронь/резерв»)), точечные ретраи и изоляция poison pills в DLQ.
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

1. **Атомарная запись:** договор и команда в `outbox_messages` (таблица исходящих сообщений (Outbox) — почтовая метафора Outbox/Inbox сразу задаёт направление потока и гарантию доставки) сохраняются в одной короткой транзакции.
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
- **Table Bloat:** требуется тюнинг `autovacuum` (системный ID транзакции создания версии строки в PostgreSQL — используется как бесплатный токен оптимистической блокировки (IsRowVersion)), фоновая очистка или партиционирование по дням с `DROP TABLE`.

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

## 6. Код в проекте ProductsFlow

- [`backend/libs/ProductsFlow.Kernel.Platform/Outbox/ILeasedOutbox.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Platform/Outbox/ILeasedOutbox.cs) — интерфейс Leased Outbox с захватом пачки и fencing-подтверждением по `lease_id`.
- [`backend/libs/ProductsFlow.Persistence.Postgres/Outbox/PostgresOutboxFactory.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Persistence.Postgres/Outbox/PostgresOutboxFactory.cs) — реализация `FOR UPDATE SKIP LOCKED` и аренды записей Outbox в PostgreSQL.
- [`backend/libs/ProductsFlow.Persistence.Postgres/EntityFramework/Configurations/CommandInboxRowConfiguration.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Persistence.Postgres/EntityFramework/Configurations/CommandInboxRowConfiguration.cs) — конфигурация таблицы Transactional Inbox с уникальным ключом `(message_id, consumer_name)`.
- [`backend/libs/ProductsFlow.Messaging.Kafka/Producers/ConfluentKafkaProducer.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Messaging.Kafka/Producers/ConfluentKafkaProducer.cs) — продьюсер Apache Kafka с идемпотентностью и пробросом `traceparent`.
- [`backend/libs/ProductsFlow.Messaging.RabbitMq/Consumers/RabbitMqCommandConsumer.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Messaging.RabbitMq/Consumers/RabbitMqCommandConsumer.cs) — консьюмер команд RabbitMQ с ручным `ACK`, retry и DLQ.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. Разделение ролей: RabbitMQ vs Apache Kafka (~1 мин).**
> «В распределённых системах я разделяю транспорт по смыслу сообщений. **RabbitMQ** (с MassTransit) идеально подходит для приватных *команд* оркестрации саги: брокер маршрутизирует сообщение по Exchange/Queue, удаляет его после `ACK` и из коробки поддерживает retry-лестницу и DLQ. **Apache Kafka** — это неизменяемый распределённый лог для публичных *событий*: сообщения хранятся по retention, партиционируются по ключу агрегата (`deal_id` (идентификатор сделки/брони — явное имя сущности перед Id предотвращает перепутывание двух Guid-параметров местами) / `order_id`, гарантируя порядок внутри одной сделки), и десятки независимых Consumer Groups (витрина доски, поиск OpenSearch, DWH) читают и переигрывают (`replay`) поток независимо друг от друга».
>
> **2. Надёжный консьюмер Kafka и RabbitMQ (~1 мин).**
> «Чтобы не терять сообщения и не ловить «перекос» коммитов, в Kafka мы отключаем `EnableAutoCommit` и коммитим offset вручную строго **после** фиксации результата в БД или проекции, а на продьюсере (`ConfluentKafkaProducer.cs`) включаем `EnableIdempotence = true` и `Acks.All`. В RabbitMQ (`RabbitMqCommandConsumer.cs`) включаем Publisher Confirms, ограничиваем `prefetch` и чётко различаем транзиентные сбои (retry с backoff + jitter) и poison pills (уводим в DLQ/DLT, чтобы одно битое сообщение не заморозило всю партицию)».
>
> **3. Dual-Write и Leased Outbox с `SKIP LOCKED` (~1 мин).**
> «Классический баг — сохранить заказ в БД и отдельно вызвать `broker.Publish()`: если сервис упадёт между двумя шагами или брокер недоступен, данные разъедутся (Dual-Write). Решаем через **Transactional Outbox** (`PostgresOutboxFactory.cs`): бизнес-сущность и запись события коммитятся в **одной** локальной ACID-транзакции. Чтобы масштабировать публикацию на несколько воркеров без удержания SQL-транзакции на время сетевого I/O, используем **Leased Outbox**: короткая транзакция берёт пачку через `SELECT ... FOR UPDATE SKIP LOCKED` и ставит `lease_id + lease_expires_at`, публикация в брокер идёт вне транзакции БД, а затем короткий батч-апдейт закрывает строки с fencing-проверкой `WHERE id = ANY(...) AND lease_id = @lease_id`».
>
> **4. Transactional Inbox против `at-least-once` дублей (~1 мин).**
> «Поскольку Outbox и брокеры дают гарантию **at-least-once** (воркер может упасть сразу после публикации до отметки `Sent`), потребитель обязан быть идемпотентным. На стороне консьюмера мы ставим **Transactional Inbox** (`CommandInboxRowConfiguration.cs`): в одной транзакции с бизнес-эффектом делаем оптимистичный `INSERT INTO inbox_messages ... ON CONFLICT (message_id, consumer_name) DO NOTHING`. Если `rowsAffected == 0` — это дубль, откатываемся и сразу шлём `ACK` в брокер; если `1` — применяем бизнес-эффект, коммитим БД и только потом отправляем `ACK`. Вместе Outbox + Inbox дают **Effectively-Once**».
>
> **5. Чем `Inbox` отличается от `Idempotency-Key` в REST API (~1 мин).**
> «На интервью часто просят сравнить `Inbox` и `Idempotency-Key`. Оба защищают от повторов, но на разных границах: `Inbox` стоит на асинхронном брокере (где payload неизменен, а реакция на дубль — тихий `ACK` и хранение 7–14 дней), а `Idempotency-Key` — на синхронном REST-периметре (где обязательно сверять HMAC-отпечаток тела запроса, чтобы отдать `422` при подмене payload, `409` если первый запрос ещё `Processing`, и сохранённый JSON-ответ при успешном повторе)».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `Leased Outbox` vs `Debezium CDC` | «Когда вы бы всё-таки перешли с SQL-polling Outbox на Debezium CDC?» | При сверхвысоком потоке записи (> 5–10k событий/с) или жёстком требовании к лагу < 10–20 мс, когда polling начинает заметно грузить IOPS и autovacuum PostgreSQL. |
| `Outbox` Table Bloat | «Как бороться с раздуванием таблицы `outbox_messages`, если через неё проходит 10 млн строк в день?» | Либо агрессивный `autovacuum` + пакетная очистка (`OutboxRetentionCleanupService`), либо дневное `RANGE`-партиционирование по `created_at` с мгновенным `DROP TABLE` старой партиции. |
| `Kafka` Rebalancing | «Что происходит с консьюмерами при деплое нового пода и как снизить паузы ребалансировки?» | Используем `CooperativeStickyAssignor` (инкрементальная ребалансировка без полной остановки мира) и корректный `Graceful Shutdown` (закрытие консьюмера до `SIGKILL`). |
| `Kafka` порядок событий | «Если у топика 12 партиций и нужно увеличить до 24 — что случится с порядком по `deal_id`?» | Хеш `murmur2(key) % N` изменится, и новые события того же ключа попадут в другую партицию — поэтому число партиций закладывают с запасом заранее или дренажат/мигрируют в новый топик `v2`. |
| `Transactional Outbox` + Event Sourcing | «Нужен ли отдельный Outbox, если у нас уже есть Event Store?» | Event Store сам является append-only журналом (можно стримить из него по `global_position`), но явный Outbox часто удобнее, когда внешние интеграционные события отличаются от внутренних доменных событий. |
