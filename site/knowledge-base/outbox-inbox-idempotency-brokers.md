# Сообщения и надёжность: Kafka vs RabbitMQ, Leased Outbox (`SKIP LOCKED`), Inbox и `Idempotency-Key`

Конспект об архитектуре надёжной доставки в распределённых системах на .NET. Внутри разобраны причины использовать RabbitMQ и Apache Kafka в одном проекте, настройка ручного коммита offset и защита от Poison Pill в Kafka, пошаговая реализация Leased Outbox с `FOR UPDATE SKIP LOCKED`, Transactional Inbox и сравнение Inbox с `Idempotency-Key` (ключ идемпотентности защищает от дублей при ретраях, а суффикс `_v2` в `fingerprint_v2` позволяет бесшовно сменить алгоритм хеширования) на HTTP-периметре.

## 1. Apache Kafka vs RabbitMQ: зачем оба брокера вместе

**RabbitMQ** работает по принципу «умный брокер, простой консьюмер» (Message Queue). Брокер маршрутизирует адресные команды через цепочку Exchange, Binding и Queue, поддерживает точечные повторы и DLQ, а после `Consumer ACK` удаляет сообщение.

**Apache Kafka** работает по принципу «простой брокер, умный консьюмер» (Event Streaming). Это распределённый append-only лог с хранением на диске (`retention`), независимым чтением несколькими Consumer Groups и возможностью перечитать историю с нуля (`replay`).

| Критерий | RabbitMQ (очереди команд + MassTransit Saga) | Apache Kafka (поток событий) |
| --- | --- | --- |
| Семантика | Команда («Сделай X»): приватная, для одного исполнителя. | Событие или факт («X произошло»): публичное, для множества подписчиков. |
| Маршрутизация | Гибкая через Exchange, Binding и Queue (Direct, Topic, Fanout, Headers). | Фиксированная: публикация в `Topic` с партиционированием по ключу (`DealId`). |
| Жизненный цикл | Удаляется из очереди сразу после `Consumer ACK`. | Сохраняется в логе на срок `retention` независимо от прочтения. |
| Повторное чтение (Replay) | Отсутствует: новый сервис не прочитает старую историю. | Нативный `offset replay` позволяет пересобрать проекцию с нуля. |
| Порядок сообщений | Сохраняется внутри очереди, но нарушается при requeue и retry. | Строго гарантирован внутри одной партиции (ключ агрегата `DealId`). |
| Обработка сбоев | Из коробки есть точечный Retry (backoff + jitter) и DLQ (`_error`) без остановки очереди. | Битое сообщение блокирует партицию, пока обработчик не уведёт его в Dead Letter Topic (DLT). |

### Применение в лизинговой ERP и компромисс

- Связка **RabbitMQ + MassTransit** отвечает за оркестрацию команд саги, точечные ретраи и изоляцию poison pills в DLQ. Примеры команд: `ReserveAssetCommand` (команда «зарезервировать актив»: глагол `reserve` «временно закрепить ресурс», объект `asset` и суффикс `Command`) и `ReleaseAssetReservationCommand` (освободить резервирование актива: глагол `release` «снимать блокировку», `asset` «актив» и `reservation` «бронь»).
- **Apache Kafka** несёт публичный поток фактов `leasing.deal-events.v1` (`DealInitiated`, `DealConfirmed`, `AssetAssigned`) для независимых групп: витрины доски договоров в PostgreSQL, поиска в OpenSearch, аналитики и Power BI.
- Два брокера удваивают эксплуатационные расходы: команде нужно мониторить Kafka lag вместе с очередями и DLQ RabbitMQ. В небольшой системе разумно ограничиться одним RabbitMQ.

## 2. Ручной коммит Offset и Poison Pill в Apache Kafka

При `EnableAutoCommit = true` клиентский драйвер фиксирует смещение по таймеру, даже если запись в БД ещё не завершилась. При падении пода такие события теряются (`at-most-once`). Отключение автокоммита и фиксация offset строго после записи в БД переводят обработку в контролируемый `at-least-once`.

### Конфигурация и цикл обработки (`Confluent.Kafka`)

```csharp
var config = new ConsumerConfig
{
    BootstrapServers = "kafka:9092",
    // Все экземпляры сервиса с одним GroupId делят между собой партиции топика
    GroupId = "deal-projection-group",
    // Отключаем фоновый автокоммит по таймеру, чтобы не терять события при падении до записи в БД
    EnableAutoCommit = false,
    // Если для новой группы ещё нет сохранённого offset, начинаем читать с начала партиции
    AutoOffsetReset = AutoOffsetReset.Earliest,
    // Явно управляем сохранением offset, не позволяя библиотеке помечать его при чтении
    EnableAutoOffsetStore = false
};

using var consumer = new ConsumerBuilder<string, string>(config).Build();
consumer.Subscribe("leasing.deal-events.v1");

try
{
    while (!cancellationToken.IsCancellationRequested)
    {
        // Получаем очередное сообщение из назначенной партиции
        var consumeResult = consumer.Consume(cancellationToken);
        if (consumeResult == null) continue;

        // 1. Сначала применяем проекцию в БД (если процесс упадёт здесь, offset не сдвинется)
        await UpdateDealProjectionAsync(consumeResult.Message.Value, cancellationToken);

        // 2. Только после успешной фиксации в БД коммитим offset (consumeResult.Offset + 1)
        consumer.Commit(consumeResult);
    }
}
catch (OperationCanceledException)
{
    // Корректно выходим из Consumer Group (Graceful Shutdown), чтобы ускорить ребалансировку
    consumer.Close();
}
```

### Идемпотентная проекция, Poison Pill и ребалансировка

- Чтобы защититься от дубля при падении между записью в БД и вызовом `Commit()`, проекция проверяет монотонную версию события:

```sql
-- Применяем обновление только если пришедшее событие новее сохранённой версии проекции.
-- Повторная доставка или запоздалое старое событие безопасно обновят 0 строк.
UPDATE deal_projections
SET status = @status, version = @eventVersion, updated_at = NOW()
WHERE deal_id = @dealId AND version < @eventVersion;
```

- Для высокого throughput offset коммитят пачками (раз в `N` сообщений или по таймеру) и обязательно фиксируют прогресс в `SetPartitionsRevokedHandler` перед ребалансировкой.
- Ошибки десериализации (**Poison Pill**, `ConsumeException`) перехватывают, отправляют битое сообщение с заголовком причины в **Dead Letter Topic (DLT)** и принудительно коммитят его offset (`consumer.Commit(ex.ConsumerRecord)`), чтобы не блокировать всю партицию.
- Если обработка батча занимает больше `max.poll.interval.ms` (по умолчанию 5 минут), координатор исключает консьюмер из группы и бросает `CommitFailedException`. Тяжёлые батчи нужно дробить на меньшие чанки.

## 3. Leased Outbox с `FOR UPDATE SKIP LOCKED` в PostgreSQL

Паттерн **Transactional Outbox** решает проблему **Dual-Write**, когда сервис не может атомарно записать данные в БД и отправить сообщение в брокер без 2PC. Сервис сохраняет бизнес-сущность и запись события в одной локальной SQL-транзакции. Затем несколько параллельных воркеров забирают очередь пачками без взаимных блокировок, публикуют сообщения в брокер **вне SQL-транзакции** и закрывают строки с проверкой `lease_id` (fencing token).

> **Главная ошибка:** писать сущность в БД и сразу вызывать `broker.Publish()` в отдельном шаге (Dual-Write), либо держать открытую SQL-транзакцию во время отправки в RabbitMQ или Kafka. При падении сервиса между коммитом и `Publish()` событие теряется навсегда, а сетевой I/O внутри транзакции быстро исчерпывает пул соединений БД. Всегда записывайте событие в `outbox_messages` в той же локальной транзакции и публикуйте его отдельным воркером с арендой (`lease_id`).

#### Схема таблицы и частичный индекс

```sql
-- Создаём таблицу Outbox для надёжной асинхронной публикации событий/команд из БД
-- без потери сообщений при сбое брокера сообщений или сети после коммита транзакции.
CREATE TABLE outbox_messages (
    -- Уникальный идентификатор сообщения (используется для дедупликации и идемпотентности на стороне потребителя).
    id UUID PRIMARY KEY,
    -- Тип события или команды (например, 'ContractRegistered', 'ReleaseAssetReservation'),
    -- чтобы обработчик/relay знал, как маршрутизировать и интерпретировать сообщение.
    event_type VARCHAR(128) NOT NULL,
    -- Полезная нагрузка сообщения в формате JSONB (данные события, ID сущностей и т.д.):
    -- позволяет хранить гибкую структуру и при необходимости индексировать поля внутри JSON.
    payload JSONB NOT NULL,
    -- Время создания записи в часовом поясе (TIMESTAMPTZ): нужно для FIFO-обработки в порядке возникновения
    -- и для диагностики задержек доставки.
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    -- Текущий жизненный цикл сообщения ('Pending' — ждёт отправки, 'Processing' — захвачено воркером,
    -- 'Sent' — успешно отправлено, 'Failed' — исчерпаны попытки / фатальная ошибка).
    status VARCHAR(32) NOT NULL DEFAULT 'Pending', -- 'Pending', 'Processing', 'Sent', 'Failed'
    -- Идентификатор текущей «аренды» (захвата) сообщения конкретным воркером:
    -- защищает от того, что старый зависший воркер перезапишет результат нового воркера.
    lease_id UUID NULL,
    -- Момент истечения аренды: если воркер упал и не успел завершить обработку,
    -- другой воркер сможет безопасно перехватить сообщение после этого времени.
    lease_expires_at TIMESTAMPTZ NULL,
    -- Счётчик уже выполненных попыток отправки: нужен для контроля лимита ретраев
    -- и перевода проблемного сообщения в 'Failed' / DLQ.
    retry_count INT NOT NULL DEFAULT 0,
    -- Время успешного завершения обработки (или финального перевода в 'Failed'):
    -- полезно для мониторинга, аудита и очистки/архивации старых записей.
    processed_at TIMESTAMPTZ NULL
);
-- Частичный индекс для быстрого поиска сообщений, готовых к обработке или перехвату протухшей аренды.
-- Индексируем только активные статусы ('Pending' и 'Processing'), чтобы индекс был компактным и быстрым,
-- а уже отправленные ('Sent') записи не засоряли его.
CREATE INDEX ix_outbox_pending_leased
ON outbox_messages (created_at ASC)
WHERE status = 'Pending' OR status = 'Processing';
```

> #### Связь с паттерном Saga и Pivot
> - **Атомарность фиксации шага:** изменение бизнес-состояния и запись в `outbox_messages` выполняются в одной локальной транзакции БД.
> - **Устойчивость к зависанию воркеров (`lease_id` + `lease_expires_at`):** если воркер упал во время отправки или ожидания ответа, аренда истечёт, и другой экземпляр безопасно перехватит запись.
> - **Идемпотентность:** из-за ретраев и перехвата аренды сообщение может прийти повторно. Потребитель обязан дедуплицировать обработку по `id` сообщения и стабильному идентификатору бизнес-операции.

### Четыре шага работы воркера Outbox

#### 1. Атомарная запись
Сервис сохраняет бизнес-сущность (например, договор или состояние сделки) и запись в `outbox_messages` в **одной короткой локальной транзакции** БД.
- Если транзакция откатится, БД не сохранит ни состояние сущности, ни сообщение.
- Если транзакция закоммитится, БД гарантированно зафиксирует оба изменения без риска потерять команду или событие при сбое брокера или сети сразу после коммита.

#### 2. Конкурентный захват пачки (`FOR UPDATE SKIP LOCKED`)
Несколько экземпляров воркера опрашивают таблицу параллельно. Конструкция `FOR UPDATE SKIP LOCKED` блокирует выбранные строки для текущей транзакции, а другие воркеры сразу пропускают уже захваченные записи и не ждут снятия блокировок.

```sql
-- Шаг 1 CTE: выбираем пачку до 50 сообщений, готовых к обработке, и ставим на них row-level lock.
WITH available_batch AS (
    SELECT id
    FROM outbox_messages
    -- Берём новые сообщения или зависшие в 'Processing', у которых протух срок аренды
    WHERE status = 'Pending'
       OR (status = 'Processing' AND lease_expires_at < NOW())
    -- Обрабатываем в порядке создания (FIFO) с учётом частичного индекса по created_at
    ORDER BY created_at ASC
    LIMIT 50
    -- Пропускаем строки, уже захваченные другими воркерами, чтобы избежать ожидания и лишних конфликтов
    FOR UPDATE SKIP LOCKED
)
-- Шаг 2: атомарно переводим захваченную пачку в 'Processing' и выдаём аренду воркеру
UPDATE outbox_messages o
SET
    -- Помечаем, что сообщение сейчас в работе
    status = 'Processing',
    -- Уникальный ID текущей аренды воркера (fencing token для защиты от «зомби»-воркеров)
    lease_id = @currentWorkerLeaseId,
    -- Время истечения аренды: если воркер упадёт/зависнет, другой воркер перехватит пачку через 15 сек
    lease_expires_at = NOW() + INTERVAL '15 seconds',
    -- Увеличиваем счётчик попыток, чтобы контролировать ретраи и порог перевода в Failed/DLQ
    retry_count = retry_count + 1
FROM available_batch b
WHERE o.id = b.id
-- Возвращаем захваченные сообщения наружу, чтобы воркер отправил их в брокер
RETURNING o.id, o.event_type, o.payload;
```

#### 3. Публикация в брокер вне SQL-транзакции
Транзакция шага 2 закрывается сразу после захвата пачки. Соединение с PostgreSQL возвращается в пул **до начала сетевого I/O** в RabbitMQ, Kafka или внешний сервис.
- Медленный или недоступный брокер не держит открытые транзакции и коннекты к БД.
- Если воркер зависнет дольше `lease_expires_at` (например, на GC-паузе или сетевом зависании), другой воркер перехватит пачку после истечения аренды.

#### 4. Пакетное закрытие с fencing token
После успешной отправки пачки в брокер воркер обновляет статусы **только для тех строк, где всё ещё действует его `lease_id`**. Если аренда истекла и строку перехватил другой воркер, старый воркер не перезапишет чужую аренду и чужой результат.

```sql
-- Закрываем пачку успешно опубликованных сообщений только при совпадении fencing token (lease_id)
UPDATE outbox_messages
SET
    -- Фиксируем успешную отправку сообщения в брокер
    status = 'Sent',
    -- Сохраняем время завершения обработки для аудита, метрик и ретеншена
    processed_at = NOW(),
    -- Сбрасываем аренду, так как обработка завершена
    lease_id = NULL,
    lease_expires_at = NULL
WHERE id = ANY(@processedIds)
  -- Fencing-проверка: защищает от гонки, если воркер «завис» (например, на GC-паузе),
  -- аренда истекла, другой воркер перехватил запись, а старый воркер очнулся позже
  AND lease_id = @currentWorkerLeaseId;
```

---

### Компромиссы Outbox

- **Polling vs Debezium CDC:** опрос по SQL (`polling`) проще в эксплуатации, отладке и деплое, когда допустим лаг 50-200 мс. Команде не нужно поддерживать Kafka Connect, коннекторы и следить за replication slot в PostgreSQL. CDC лучше подходит для минимальных задержек и высоких потоков, но усложняет инфраструктуру.
- **Строго At-Least-Once:** если воркер упал или потерял сеть уже после публикации в брокер, но до выполнения шага 4 (`UPDATE ... status = 'Sent'`), сообщение останется в `Processing`. После истечения `lease_expires_at` другой воркер отправит его повторно. Поэтому потребитель обязан быть **идемпотентным** (дедупликация по `id` сообщения или стабильному бизнес-идентификатору операции).
- **Table Bloat:** частые `UPDATE` в PostgreSQL создают мёртвые версии строк (dead tuples), из-за чего таблица и индексы разрастаются (`table bloat`). Чтобы контролировать размер и скорость, настраивают более агрессивный `autovacuum` на таблицу, удаляют или архивируют старые `Sent`-записи батчами либо вводят партиционирование по дням с быстрым `DROP TABLE` старых партиций.

## 4. Transactional Inbox и сравнение с `Idempotency-Key` в REST API

**Transactional Inbox** работает как зеркальная половина Outbox на стороне потребителя. Сервис сохраняет `message_id` в таблице `inbox_messages` в той же локальной транзакции, что и бизнес-эффект. Это даёт семантику **Effectively-Once** поверх `at-least-once`.

> #### Идемпотентный потребитель с таблицей Inbox (`inbox_messages`)
> При доставке **At-Least-Once** (например, из Outbox в брокер сообщений) одно и то же событие может прийти в консьюмер дважды. Таблица `inbox_messages` фиксирует факт обработки конкретного сообщения конкретным потребителем в **одной локальной транзакции** с изменением бизнес-состояния.

#### 1. Схема и оптимистичный `INSERT` без лишнего `SELECT` таблицы `inbox_messages`

```sql
-- Таблица Inbox для дедупликации входящих сообщений и обеспечения идемпотентной обработки
-- в рамках локальной транзакции потребителя (пара "сообщение + консьюмер").
CREATE TABLE inbox_messages (
    -- Уникальный идентификатор входящего сообщения (обычно совпадает с outbox_messages.id
    -- или стабильным ID события/команды).
    message_id UUID NOT NULL,
    -- Имя потребителя/обработчика: позволяет разным сервисам или разным хендлерам
    -- независимо обработать одно и то же событие, но не даёт одному консьюмеру
    -- повторно выполнить логику для того же message_id.
    consumer_name VARCHAR(128) NOT NULL,
    -- Время первого получения/фиксации сообщения в Inbox (с учётом часового пояса).
    received_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    -- Время успешного завершения бизнес-логики для этого сообщения;
    -- NULL означает, что запись вставлена, но транзакция ещё не закоммичена (или упала до коммита).
    processed_at TIMESTAMPTZ NULL,
    -- Составной первичный ключ гарантирует уникальность пары (message_id, consumer_name)
    -- на уровне БД даже при конкурентной доставке дубликата двумя воркерами.
    PRIMARY KEY (message_id, consumer_name)
);
```

#### 2. Обработчик на C# с атомарной фиксацией и `ACK` после коммита

```csharp
// Открываем локальную транзакцию БД, чтобы запись в Inbox и применение бизнес-эффекта
// прошли атомарно (либо оба зафиксируются, либо оба откатятся).
await using var tx = await dbContext.Database.BeginTransactionAsync(ct);
// Пытаемся зарегистрировать входящее сообщение для конкретного consumer_name.
// ON CONFLICT DO NOTHING безопасно отрабатывает при конкурентном дубликате:
// вернёт 0, если пара (message_id, consumer_name) уже существует.
var rowsAffected = await dbContext.Database.ExecuteSqlRawAsync(@"
    INSERT INTO inbox_messages (message_id, consumer_name, received_at)
    VALUES (@msgId, @consumer, NOW())
    ON CONFLICT (message_id, consumer_name) DO NOTHING;",
    msgIdParam, consumerParam, ct);
// Если строка уже была — сообщение уже принято/обработано этим консьюмером ранее.
if (rowsAffected == 0)
{
    // Завершаем пустую транзакцию, подтверждаем брокеру получение дубля и выходим,
    // не повторяя побочные бизнес-эффекты.
    await tx.RollbackAsync(ct);
    await consumerContext.Ack(); // дубликат — убираем из очереди
    return;
}
// Выполняем бизнес-операцию (обновляем агрегат/состояние, пишем новый Outbox-шаг саги и т.д.)
// в контексте той же транзакции БД.
await ApplyBusinessEffectAsync(eventPayload, ct);
// Отмечаем время успешного применения бизнес-эффекта перед фиксацией транзакции.
await dbContext.Database.ExecuteSqlRawAsync(@"
    UPDATE inbox_messages
    SET processed_at = NOW()
    WHERE message_id = @msgId AND consumer_name = @consumer;",
    msgIdParam, consumerParam, ct);
// Фиксируем изменения в БД: теперь и бизнес-состояние, и факт обработки в Inbox видны остальным.
await tx.CommitAsync(ct);
// Подтверждаем сообщение брокеру строго ПОСЛЕ успешного коммита в БД:
// если процесс упадёт до CommitAsync, транзакция откатится, ACK не уйдёт,
// и брокер безопасно доставит сообщение повторно.
await consumerContext.Ack(); // ACK строго ПОСЛЕ коммита БД
```

> ### 3. Ключевые детали и нюансы
> - **Почему `ACK` строго после `CommitAsync`:** если отправить `ACK` до коммита и упасть при сохранении в БД, брокер посчитает сообщение доставленным, а в БД изменений не будет. Произойдёт потеря события. При `ACK` после коммита возможна только повторная доставка, которую отсечёт `ON CONFLICT DO NOTHING`.
> - **Почему `consumer_name` входит в первичный ключ:** одно доменное событие часто читают несколько независимых обработчиков (например, обновление проекции и запуск следующего шага саги). Составной ключ `(message_id, consumer_name)` изолирует их идемпотентность друг от друга.
> - **Сценарий падения в середине транзакции:** если `ApplyBusinessEffectAsync` выбросит исключение до `CommitAsync`, транзакция откатится целиком. БД откатит и вставку в `inbox_messages`, и частичные изменения сущности. При повторной доставке сообщение снова пройдёт обработку с чистого листа.
> - **Очистка и рост таблицы:** как и `outbox_messages`, таблицу `inbox_messages` нужно чистить батчами по `received_at` или `processed_at` (с учётом максимального TTL и задержки доставки из брокера) либо партиционировать, чтобы не росли bloat и размер индексов.

- При одновременной гонке двух реплик побеждает первая. Вторая получает `rowsAffected == 0` и безопасно откатывается.
- При падении воркера до `CommitAsync` откатываются и бизнес-эффект, и строка Inbox. Сообщение без ACK возвращается в очередь.

### В чём разница между `Idempotency-Key` (REST API) и `Inbox` (брокер)

| Критерий | `Idempotency-Key` (HTTP REST API) | `Inbox` (Consumer брокера) |
| --- | --- | --- |
| Среда и протокол | Синхронный HTTP/1.1 или HTTP/2 (от клиента к BFF и API). | Асинхронный брокер (RabbitMQ или Kafka). |
| Инициатор повтора | Двойной клик пользователя, ретрай мобильного клиента или прокси. | Брокер или Outbox-воркер из-за потери ACK или сетевого сбоя. |
| Что хранится в БД | `idempotency_key`, HMAC-отпечаток тела, статус (`Processing`/`Completed`), HTTP-код и JSON-ответ. | `message_id`, `consumer_name`, `received_at`, `processed_at`. |
| Реакция на дубль | Возврат сохранённого HTTP-ответа (`200`/`202`), `409` если `Processing`, `422` если изменилось тело. | Подавление бизнес-логики, откат транзакции и отправка `ACK` в брокер. |
| Проверка подмены payload | Обязательна сверка HMAC/SHA-256 тела запроса. | Не требуется, потому что у сообщения в брокере неизменяемые `message_id` и payload. |
| Окно хранения (TTL) | Короткое (обычно 24-48 ч или по окну клиентских повторов). | Длиннее (7-14 дней, с учётом retry и восстановления DLQ). |

## 5. Как это выглядит в БД (пример строк)

Таблица `outbox_messages` в PostgreSQL (Leased Outbox с арендой воркера):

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

- [`backend/libs/ProductsFlow.Kernel.Platform/Outbox/ILeasedOutbox.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Kernel.Platform/Outbox/ILeasedOutbox.cs): интерфейс Leased Outbox с захватом пачки и fencing-подтверждением по `lease_id`.
- [`backend/libs/ProductsFlow.Persistence.Postgres/Outbox/PostgresOutboxFactory.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Persistence.Postgres/Outbox/PostgresOutboxFactory.cs): реализация `FOR UPDATE SKIP LOCKED` и аренды записей Outbox в PostgreSQL.
- [`backend/libs/ProductsFlow.Persistence.Postgres/EntityFramework/Configurations/CommandInboxRowConfiguration.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Persistence.Postgres/EntityFramework/Configurations/CommandInboxRowConfiguration.cs): конфигурация таблицы Transactional Inbox с уникальным ключом `(message_id, consumer_name)`.
- [`backend/libs/ProductsFlow.Messaging.Kafka/Producers/ConfluentKafkaProducer.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Messaging.Kafka/Producers/ConfluentKafkaProducer.cs): продьюсер Apache Kafka с идемпотентностью и пробросом `traceparent`.
- [`backend/libs/ProductsFlow.Messaging.RabbitMq/Consumers/RabbitMqCommandConsumer.cs`](https://github.com/PVMalove/CommerceFlow/blob/main/backend/libs/ProductsFlow.Messaging.RabbitMq/Consumers/RabbitMqCommandConsumer.cs): консьюмер команд RabbitMQ с ручным `ACK`, retry и DLQ.

## 7. Развёрнутый рассказ для интервью (~5 минут)

> **1. Разделение ролей: RabbitMQ vs Apache Kafka (~1 мин).**
> «В распределённых системах мы разделяем транспорт по смыслу сообщений. **RabbitMQ** с MassTransit подходит для приватных *команд* оркестрации саги: брокер маршрутизирует сообщение по Exchange и Queue, удаляет его после `ACK` и из коробки поддерживает retry-лестницу и DLQ. **Apache Kafka** работает как неизменяемый распределённый лог для публичных *событий*. Сообщения хранятся по `retention` и партиционируются по ключу агрегата (`deal_id`, идентификатор сделки или брони: явное имя сущности перед `Id` не даёт перепутать два `Guid`-параметра местами, или `order_id`), что гарантирует порядок внутри одной сделки. Несколько независимых Consumer Groups (витрина доски, поиск OpenSearch, DWH) читают и переигрывают (`replay`) поток независимо друг от друга».
>
> **2. Надёжный консьюмер Kafka и RabbitMQ (~1 мин).**
> «Чтобы не терять сообщения и избегать перекоса коммитов, в Kafka мы отключаем `EnableAutoCommit` и коммитим offset вручную строго **после** фиксации результата в БД или проекции. На продьюсере (`ConfluentKafkaProducer.cs`) включаем `EnableIdempotence = true` и `Acks.All`. В RabbitMQ (`RabbitMqCommandConsumer.cs`) включаем Publisher Confirms, ограничиваем `prefetch` и разделяем транзиентные сбои (retry с backoff и jitter) и poison pills (уводим в DLQ или DLT, чтобы одно битое сообщение не остановило партицию)».
>
> **3. Dual-Write и Leased Outbox с `SKIP LOCKED` (~1 мин).**
> «Если сохранить заказ в БД и отдельно вызвать `broker.Publish()`, при падении сервиса между шагами или сбое брокера данные разъедутся (Dual-Write). Мы закрываем эту проблему через **Transactional Outbox** (`PostgresOutboxFactory.cs`): бизнес-сущность и запись события коммитятся в **одной** локальной ACID-транзакции. Чтобы масштабировать публикацию на несколько воркеров без удержания SQL-транзакции на время сетевого I/O, используем **Leased Outbox**. Короткая транзакция берёт пачку через `SELECT ... FOR UPDATE SKIP LOCKED` и выставляет `lease_id` и `lease_expires_at`, публикация в брокер идёт вне транзакции БД, а затем короткий батч-апдейт закрывает строки с fencing-проверкой `WHERE id = ANY(...) AND lease_id = @lease_id`».
>
> **4. Transactional Inbox против `at-least-once` дублей (~1 мин).**
> «Outbox и брокеры дают гарантию **at-least-once**: воркер может упасть сразу после публикации до отметки `Sent`. Поэтому потребитель обязан быть идемпотентным. На стороне консьюмера работает **Transactional Inbox** (`CommandInboxRowConfiguration.cs`). В одной транзакции с бизнес-эффектом мы выполняем оптимистичный `INSERT INTO inbox_messages ... ON CONFLICT (message_id, consumer_name) DO NOTHING`. Если `rowsAffected == 0`, это дубль: транзакция откатывается и консьюмер сразу шлёт `ACK` в брокер. Если `rowsAffected == 1`, мы применяем бизнес-эффект, коммитим БД и только потом отправляем `ACK`. Вместе Outbox и Inbox дают **Effectively-Once**».
>
> **5. Чем `Inbox` отличается от `Idempotency-Key` в REST API (~1 мин).**
> «Оба механизма защищают от повторов, но работают на разных границах. `Inbox` стоит на асинхронном брокере, где payload неизменен, реакция на дубль сводится к тихому `ACK`, а записи хранятся 7-14 дней. `Idempotency-Key` стоит на синхронном REST-периметре. Там обязательно сверять HMAC-отпечаток тела запроса, чтобы отдать `422` при подмене payload, вернуть `409`, если первый запрос ещё в `Processing`, и отдать сохранённый JSON-ответ при успешном повторе».

## 8. Куда может повести разговор интервьюер

| Если ты упомянул... | Что может спросить интервьюер | Вектор сильного ответа |
| --- | --- | --- |
| `Leased Outbox` vs `Debezium CDC` | «Когда вы бы всё-таки перешли с SQL-polling Outbox на Debezium CDC?» | При сверхвысоком потоке записи (более 5-10k событий/с) или жёстком требовании к лагу менее 10-20 мс, когда polling начинает заметно грузить IOPS и `autovacuum` PostgreSQL. |
| `Outbox` Table Bloat | «Как бороться с раздуванием таблицы `outbox_messages`, если через неё проходит 10 млн строк в день?» | Настройте агрессивный `autovacuum` с пакетной очисткой (`OutboxRetentionCleanupService`) или перейдите на дневное `RANGE`-партиционирование по `created_at` с мгновенным `DROP TABLE` старой партиции. |
| `Kafka` Rebalancing | «Что происходит с консьюмерами при деплое нового пода и как снизить паузы ребалансировки?» | Используйте `CooperativeStickyAssignor` для инкрементальной ребалансировки без полной остановки обработки и настройте `Graceful Shutdown` (закрытие консьюмера до `SIGKILL`). |
| `Kafka` порядок событий | «Если у топика 12 партиций и нужно увеличить до 24, что случится с порядком по `deal_id`?» | Хеш `murmur2(key) % N` изменится, и новые события того же ключа попадут в другую партицию. Поэтому число партиций закладывают с запасом заранее либо выполняют дренаж и миграцию в новый топик `v2`. |
| `Transactional Outbox` + Event Sourcing | «Нужен ли отдельный Outbox, если у нас уже есть Event Store?» | Event Store сам работает как append-only журнал (из него можно стримить по `global_position`). Но отдельный Outbox часто удобнее, когда внешние интеграционные события отличаются от внутренних доменных событий. |
