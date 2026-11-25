# Паттерны: Outbox, Inbox, Идемпотентность, Saga и Брокеры (RabbitMQ vs Kafka)

> Глубокий разбор распределённой согласованности в ProductsFlow: как сервисы обмениваются событиями без потери данных, как работает `OrderSagaStateMachine`, чем Leased Outbox лучше обычного Outbox и почему в платформе используются одновременно RabbitMQ и Apache Kafka.

---

## 1. Фундамент: CAP, PACELC и проблема Dual Write

### CAP и PACELC
- **CAP:** при сетевом разрыве (**P**artition) распределённая система выбирает между строгой согласованностью (**C**onsistency — отклоняем запись, если нет кворума) и доступностью (**A**vailability — отвечаем, допуская расхождение).
- **PACELC** дополняет CAP: **P**artition → **A** vs **C**; **E**lse (в нормальной работе!) → **L**atency vs **C**onsistency.
  - В ProductsFlow: внутри одного сервиса (`Identity` PostgreSQL, `Catalog` Write DB) — **ACID (C)**; между сервисами (`Identity → Catalog`, `Catalog → ReadModel/Search`, `Order → Inventory → Payment`) — **Eventual Consistency (L)**, кроме критичных точек безопасности (транзакционный барьер деактивации и двухфазное подтверждение в Identity).

### Проблема Dual Write (Двойная запись)
Невозможно атомарно выполнить две независимые операции в разных системах (БД + брокер):
```csharp
// АНТИПАТТЕРН (Dual Write):
await db.SaveChangesAsync();        // 1. Коммит в PostgreSQL
await rabbitMq.PublishAsync(evt);   // 2. Упали здесь -> событие ПОТЕРЯНО навсегда!
```
Обратный порядок ещё хуже:
```csharp
await rabbitMq.PublishAsync(evt);   // 1. Опубликовали
await db.SaveChangesAsync();        // 2. Откат транзакции -> «фантомное» событие!
```
Классический **2PC (Two-Phase Commit / XA Transactions)** не применяется в микросервисах: он держит блокировки на время сети, плохо поддерживается современными брокерами/облаками и превращает сбой одного узла в блокировку всех участников.

---

## 2. Transactional Outbox и Leased Outbox

### Классический Transactional Outbox
1. Бизнес-запись и строка в таблице `outbox_messages` коммитятся в **одной локальной транзакции БД**.
2. Отдельный воркер (Publisher) периодически читает `WHERE published_at IS NULL`, отправляет в брокер с **Publisher Confirms** и помечает `published_at = now()`.

### Проблема классического Outbox под высокой нагрузкой и решение Leased Outbox (`IdentityLeasedOutbox`)

Если воркер открывает транзакцию `BEGIN → SELECT ... FOR UPDATE SKIP LOCKED → Publish в RabbitMQ → UPDATE published_at → COMMIT`, то **соединение PostgreSQL и строчные блокировки удерживаются на всё время сетевого I/O**! При подвисании брокера на 2 секунды пул соединений БД быстро исчерпывается.

**Leased Outbox (`services/Identity/src/ProductsFlow.Identity.Infrastructure/Outbox/IdentityLeasedOutbox.cs`) решает это за 2 короткие транзакции:**

```mermaid
sequenceDiagram
    participant W as IdentityDeactivationWorker
    participant PG as PostgreSQL (outbox_messages)
    participant MQ as RabbitMQ (Publisher Confirms)

    Note over W,PG: Фаза 1: Короткий Claim (миллисекунды)
    W->>PG: UPDATE outbox_messages SET lease_id = @lease, next_attempt_at = @now + 1m<br/>WHERE id IN (SELECT ... FOR UPDATE SKIP LOCKED LIMIT 16)
    PG-->>W: Возвращает 16 строк. Соединение возвращается в пул!

    Note over W,MQ: Фаза 2: Сетевой I/O БЕЗ соединения БД!
    W->>MQ: BasicPublishAsync + ожидание Publisher Confirm (2s timeout)
    MQ-->>W: Broker ACK (сообщение на диске в durable-очереди)

    Note over W,PG: Фаза 3: Защищённый Complete (миллисекунды)
    W->>PG: UPDATE outbox_messages SET published_at = @now, lease_id = NULL<br/>WHERE id = @id AND lease_id = @lease
    Note over PG: Если аренда истекла и её перехватил другой worker,<br/>lease_id уже другой → старый результат игнорируется!
```

В `Catalog` для MS SQL Server (`SqlServerOutboxTransaction`) используется аналогичная неблокирующая выборка с `WITH (UPDLOCK, READPAST, ROWLOCK)` и `OPENJSON` для батчевого обновления, плюс `Outbox.ComputeBackoff(attempts)` (экспоненциальная задержка до 5 минут при сбоях брокера).

---

## 3. Гарантии доставки, Inbox Pattern и Идемпотентность

### Почему Exactly-Once = At-Least-Once + Idempotent Consumer
Outbox даёт гарантию **At-Least-Once**: если воркер упал *после* публикации в RabbitMQ, но *до* записи `published_at` в БД, после истечения аренды сообщение будет отправлено повторно.

Чтобы дубликаты были безопасны, в ProductsFlow используются **три уровня идемпотентности**:

1. **HTTP Idempotency Key с Fingerprint (`Order` — `idempotency_keys`):**
   - Таблица `idempotency_keys(user_id, key, request_fingerprint, order_id)` с `PRIMARY KEY (user_id, key)`.
   - Клиент передаёт заголовок `Idempotency-Key` при чекауте.
   - Если пришёл повтор с тем же ключом и тем же `request_fingerprint` (`CheckoutFingerprint`) → возвращается прежний `order_id` без создания второго заказа!
   - Если пришёл тот же ключ, но с **другим** составом корзины (`request_fingerprint` не совпал) → явный конфликт (`409`), защита от случайного переиспользования ключа!
2. **State-based Idempotency (`Identity`):**
   - Повтор `PATCH /deactivate` во время ожидания возвращает тот же `pending_deactivation_id`.
   - Повтор `PATCH /activate` возвращает тот же `pending_reactivation_id`.
   - Повтор `PUT /keycloak-link` с теми же `(issuer, subject)` возвращает `200 OK`.
   - Уникальный частичный индекс `ux_identity_keycloak_reconciliation_pending_user` (`ON (user_id) WHERE completed_at IS NULL`) не даёт создать две параллельные сверки.
3. **Inbox Pattern (`processed_identity_events`, `inbox_messages`, `processed_messages`):**
   - В одной транзакции с применением бизнес-эффекта выполняется вставка `message_id` (PK) в таблицу Inbox.
   - Повторная доставка ловит конфликт уникальности (или `ON CONFLICT DO NOTHING` → `TryClaimAsync == false`), ничего не меняет и подтверждает `ACK` брокеру.

---

## 4. Retry Stages, DLQ и Manual ACK в RabbitMQ (`ProductsFlow.Messaging.RabbitMq`)

В `libs/ProductsFlow.Messaging.RabbitMq`:
- **Ручной `ACK` (`autoAck: false`):** сообщение подтверждается брокеру **только после коммита** транзакции БД.
- **Delayed Retry Queues (`Topology.DefaultRetryStages`):** вместо бесконечного мгновенного `NACK(requeue: true)` (который зацикливает отравленное сообщение и выжигает CPU!) ошибка направляет сообщение в цепочку очередей с TTL (`*.retry.5s`, `*.retry.30s`, ...), откуда по Dead-Letter Exchange (DLX) оно возвращается в основную очередь.
- **DLQ (Dead-Letter Queue):** после исчерпания всех стадий повтора сообщение попадает в DLQ для разбора оператором и безопасного replay (без потери исходного `message_id` и тела!).
- **`mandatory: true`:** для критичных маршрутов (`user.deactivation_requested.v1` в `catalog.user-events`) брокер возвращает ошибку публикации, если целевой очереди не существует — сообщение не пропадает в «чёрную дыру».

---

## 5. Паттерн Saga: Оркестрация заказа (`OrderSagaStateMachine`)

### Хореография vs Оркестрация

| Критерий | Хореография (Choreography) | Оркестрация (Orchestration) |
| --- | --- | --- |
| Как работает | Сервисы слушают события друг друга и реагируют автономно | Центральный координатор (Saga State Machine) шлёт команды и ждёт ответы |
| Плюсы | Слабая связанность, простота для 2–3 шагов | Вся логика шагов, таймаутов и компенсаций видна в одном месте |
| Минусы | Сложно отслеживать сложный процесс из 5+ шагов и компенсаций | Риск «толстого» оркестратора |
| Где в ProductsFlow | Проекции `Catalog`, цепочка `Identity ↔ Catalog` | **`OrderSagaStateMachine`** (MassTransit + PostgreSQL `order_saga`) |

### Анатомия `OrderSagaStateMachine` (`services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/`)

В теории Саг все шаги делятся на 3 категории:
1. **Compensatable Transactions** (до точки невозврата — можно откатить компенсацией):
   - `ReserveInventory` (компенсация: `ReleaseReservation`)
   - `AuthorizePayment` (компенсация: `VoidAuthorization`)
   - `AllocateInventory` (компенсация: `ReleaseAllocation`)
2. **Pivot Transaction** (точка невозврата):
   - `CapturePayment` (реальное списание денег в PSP!).
3. **Retriable Transactions** (после точки невозврата — должны гарантированно завершиться):
   - Фиксация `Completed`, публикация `OrderCompleted`, освобождение `locked_by_order_id` и очистка корзины.

```mermaid
sequenceDiagram
    autonumber
    participant Client
    participant Order as Order API + Saga
    participant Inv as Inventory Worker
    participant Pay as Payment Service / PSP

    Client->>Order: POST /checkout (Idempotency-Key)
    Note over Order: TX: Lock cart_lines (locked_by_order_id = orderId)<br/>+ idempotency_keys + orders + outbox
    Order->>Inv: Command: ReserveInventory
    Inv-->>Order: Event: InventoryReserved

    Order->>Pay: Command: AuthorizePayment (idempotency_key)
    alt Авторизация отклонена или таймаут
        Pay-->>Order: PaymentAuthorizationFailed
        Order->>Inv: Compensation: ReleaseReservation
        Inv-->>Order: ReservationReleased
        Note over Order: State → Cancelled (снимается semantic lock с корзины)
    else Авторизация успешна
        Pay-->>Order: PaymentAuthorized (auth_id)
        Order->>Inv: Command: AllocateInventory
        Inv-->>Order: InventoryAllocated
        Order->>Pay: Command: CapturePayment (capture_idempotency_key)
        alt Capture == Unknown (сетевой таймаут к PSP!)
            Note over Pay: Авто-отмена ЗАПРЕЩЕНА!<br/>Требуется ReconcileCapture в PSP
        else Capture == Captured
            Pay-->>Order: PaymentCaptured
            Note over Order: State → Completed + OrderCompleted (Outbox → Kafka/RabbitMQ)
        end
    end
```

### Semantic Lock и Compensation Version
- **Semantic Lock (`cart_lines.locked_by_order_id`):** пока сага в процессе, позиции корзины помечены `locked_by_order_id` — пользователь не может параллельно удалить товар из оформляемого заказа или запустить второй checkout тех же позиций.
- **`CompensationVersion`:** при таймауте (`OrderSagaTimeoutWorker`) и переходе в `Compensating` увеличивается версия компенсации, чтобы запоздалый ответ от предыдущего шага не сдвинул уже откатывающуюся сагу вперёд.

---

## 6. RabbitMQ vs Apache Kafka в ProductsFlow

В платформе осознанно используются **оба** брокера под разные классы задач:

| Свойство | RabbitMQ (`Catalog`, `Identity`, `Support`, `Inventory`, `Order` MassTransit) | Apache Kafka (`Order.Messaging.Kafka`, `OrderOutboxWorker`) |
| --- | --- | --- |
| Модель | Smart Broker / Dumb Consumer (exchanges, routing keys, очереди, DLX) | Dumb Broker / Smart Consumer (распределённый append-only commit log, партиции, offsets) |
| Порядок сообщений | В рамках одной очереди с 1 consumer (при retry порядок может нарушаться) | Строгий порядок **внутри партиции** (в `Order` ключ партиционирования — `OrderId`) |
| Повторное чтение (Replay) | После `ACK` сообщение удаляется из очереди | Лог хранится по retention (дни/недели) — новый сервис/аналитика может перечитать историю с offset 0 |
| Идеально для | Команд саги, RPC/подтверждений (`Catalog ↔ Identity`), task-очередей с per-message TTL retry | Событийного стриминга высокой пропускной способности, аудита заказов, аналитики (`enable.idempotence = true`) |

---

## 7. Вопросы для самопроверки и собеседования

1. Почему нельзя делать `await db.SaveChangesAsync(); await broker.PublishAsync(evt);`? Как это исправляет Transactional Outbox?
2. В чём главное преимущество **Leased Outbox** перед обычным polling-outbox внутри одной длинной транзакции БД?
3. Зачем в `idempotency_keys` хранится `request_fingerprint`, если уже есть уникальный ключ `(user_id, key)`?
4. Почему при сбое обработчика RabbitMQ нельзя просто делать `BasicNack(requeue: true)`?
5. Что такое **Pivot Transaction** в Саге? Почему при `PspCaptureOutcome.Unknown` в `Payment` запрещено автоматически запускать компенсацию?
6. Зачем в `cart_lines` нужно поле `locked_by_order_id` (Semantic Lock)?
7. Чем RabbitMQ принципиально отличается от Apache Kafka, и почему в `OrderOutboxWorker` в качестве ключа партиции Kafka выбран `OrderId`?
8. Зачем подтверждение барьера деактивации `catalog.owner_write_barrier_committed.v1` подписывается HMAC (`OwnerBarrierProof`), если оно уже летит по внутреннему RabbitMQ?
