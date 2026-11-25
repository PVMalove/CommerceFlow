# Полный разбор микросервисов ProductsFlow (System Design & Bounded Contexts)

> Архитектурная карта всех **6 доменных микросервисов** платформы ProductsFlow — **`Catalog`**, **`Order`**, **`Identity`**, **`Inventory`**, **`Payment`** и **`Support`** — с границами ответственности (Bounded Contexts), схемами БД, протоколами взаимодействия, инвариантами и двумя сквозными межсервисными сценариями.

---

## 1. Карта всей системы (System Landscape)

```mermaid
flowchart TB
    subgraph Clients["Клиенты (SPA + Telegram)"]
        WEB["catalog-web / order-web /<br/>support-web / identity-admin-web"]
        TG["Telegram Bot Users"]
    end

    KC["Keycloak 26.8.2<br/>OIDC IdP / JWKS / Token Exchange"]

    subgraph Services["Микросервисы ProductsFlow"]
        ID["Identity<br/>(PG + Host.Api + Host.Worker)"]
        CAT["Catalog<br/>(MSSQL + PG ReadModel + OpenSearch<br/>+ Redis + MinIO + 6 Hosts)"]
        ORD["Order<br/>(PG + Host.Api + OutboxWorker<br/>+ SagaWorker + Migrator)"]
        INV["Inventory<br/>(PG + Inventory.Worker)"]
        PAY["Payment<br/>(PG + PSP Gateway + Reconciliation)"]
        SUP["Support<br/>(PG + Redis + MinIO + Whisper<br/>+ Support.Api + Support.Worker)"]
    end

    subgraph Brokers["Брокеры сообщений"]
        RMQ["RabbitMQ<br/>(Direct/Topic + Retry + DLQ)"]
        KAFKA["Apache Kafka<br/>(Order Outbox / Event Log)"]
    end

    WEB -- "OIDC PKCE S256" --> KC
    WEB -- "Bearer JWT (unique aud)" --> ID & CAT & ORD & SUP
    TG <--> SUP

    CAT & SUP -- "Token Exchange → GET /me" --> ID
    ID -- "Admin REST (только Worker)" --> KC

    ID <-->|"user.* & HMAC barrier proof"| RMQ
    CAT <-->|"product.v2 / user / inv / order"| RMQ
    SUP <-->|"user.deleted.v1 / support.*"| RMQ

    ORD -- "gRPC/HTTP Quote" --> CAT
    ORD -- "Outbox Events" --> KAFKA
    ORD <-->|"Saga: Reserve / Allocate / Release"| INV
    ORD <-->|"Saga: Authorize / Capture / Void"| PAY
```

### Сводная матрица технологий по сервисам

| Сервис | Bounded Context | Write DB | Read / Search / Cache / Blob | Брокер / Транспорт | Хосты |
| --- | --- | --- | --- | --- | --- |
| **`Catalog`** | Каталог товаров, цены, изображения, tenant-изоляция | **MS SQL Server** (Event Store + Sync Projection) | **PostgreSQL** (Read-Model), **OpenSearch**, **Redis**, **MinIO/S3** | HTTP + gRPC + **RabbitMQ** | 6 (`Api`, `Migrator`, `OutboxWorker`, `OwnerWorker`, `ReadModelWorker`, `SearchWorker`) |
| **`Order`** | Корзина, чекаут, жизненный цикл заказа, сага | **PostgreSQL** (`orders`, `carts`, `order_saga`) | — | HTTP + gRPC к Catalog + **Kafka** + **MassTransit** | 4 (`Api`, `Migrator`, `OutboxWorker`, `SagaWorker`) |
| **`Identity`** | Доменные пользователи, роли, деактивация/реактивация, привязка Keycloak | **PostgreSQL** (миграции `001`–`012`) | Prometheus `/metrics` (`volatile` snapshot) | HTTP + **RabbitMQ** + Keycloak Admin REST | 2 (`Host.Api`, `Host.Worker`) |
| **`Inventory`** | Складские остатки, резервы с TTL, аллокации | **PostgreSQL** (`inventory`, `reservations`) | — | **MassTransit** (event-driven, без публичного HTTP API) | 1 (`Inventory.Worker`) |
| **`Payment`** | Платёжные авторизации (Hold), списание (Capture), отмена (Void), сверка PSP | **PostgreSQL** (`payment_authorizations`) | — | Платёжные команды/события саги + PSP adapter | Домен + инфраструктура (`Domain`, `Infrastructure`) |
| **`Support`** | Тикеты поддержки, голосовые сообщения, Telegram-бот, GDPR-удаление | **PostgreSQL** (схема `support`, EF Core) | **Redis** (realtime-доска + Telegram grants), **MinIO/S3** (приватное аудио), **Whisper** | HTTP + **RabbitMQ / MassTransit** + Telegram Bot API | 2 (`Support.Api`, `Support.Worker`) |

---

## 2. Сервис `Catalog` — эталонный Polyglot CQRS + Event Sourcing

**Путь:** `backend/services/Catalog/`

### Зона ответственности (Bounded Context)
Управление жизненным циклом товаров, их публикацией/архивацией, медиафайлами (изображениями), многотенантным доступом (`X-Catalog-Tenant`), полнотекстовым поиском и выдачей котировок (цены, видимость, доступность) для сервиса `Order`.

### Проекты и 6 хостов
- **Core:** `Catalog.Domain`, `Catalog.Application`, `Catalog.Contracts` (нулевая зависимость от Domain!).
- **Infrastructure:** `Persistence.SqlServer`, `ReadModel.Postgres`, `Search` (OpenSearch), `Storage` (MinIO/S3), `IdentityClient` (JWKS + Token Exchange → `Identity /me`), `Infrastructure` (RabbitMQ, Redis, DI).
- **Hosts:**
  1. `Catalog.Host.Api` — Minimal API (Vertical Slice REPR) + gRPC-сервер для `Order`.
  2. `Catalog.Host.Migrator` — K8s Job миграций MS SQL Server и PostgreSQL.
  3. `Catalog.Host.OutboxWorker` — публикация событий из MS SQL Server в RabbitMQ (`WITH (UPDLOCK, READPAST, ROWLOCK)`).
  4. `Catalog.Host.OwnerWorker` — потребление событий Identity (`user.deactivation_requested.v1`, `user.activated.v1`), обновление `owner_read_model` и отправка HMAC-подтверждения `catalog.owner_write_barrier_committed.v1`.
  5. `Catalog.Host.ReadModelWorker` — построение денормализованных карточек товаров в PostgreSQL Read-Model.
  6. `Catalog.Host.SearchWorker` — индексация в OpenSearch с revision-контролем и политикой Deny-by-Default.

### Ключевые инженерные решения
1. **Event Sourcing для агрегата `Product`:** состояние вычисляется чистой функцией `ProductStateEvolver`, конкурентные изменения защищены `ExpectedVersion` + в той же транзакции обновляется синхронная проекция и `outbox_messages`.
2. **CQRS без MediatR:** 3-слойный Scrutor Decorator Pipeline (`Logging → Metrics → Validation → Handler`).
3. **Транзакционный барьер записи владельца:** при создании/изменении товара берутся блокировки в строго фиксированном порядке (`catalog_tenant_memberships → owner_read_model → product/stream`), гарантируя отсутствие гонки с деактивацией и отсутствие deadlock.
4. **Deny-by-Default в поиске:** если `SearchWorker` получил событие товара раньше события статуса владельца, товар не попадает в публичную выдачу OpenSearch до подтверждения `is_active = true`.
5. **Keyset Pagination (`CatalogCursorCodec`, `search_after`):** стабильная пагинация без деградации `OFFSET`.
6. **Multi-Tenancy до каждого хранилища:** `tenant_id` изолирует SQL-строки (EF Global Query Filters + пулируемый `DbContext`), ключи Redis и запросы OpenSearch.

---

## 3. Сервис `Order` — Корзина, Чекаут, Идемпотентность и Orchestration Saga

**Путь:** `backend/services/Order/`

### Зона ответственности (Bounded Context)
Управление корзиной покупателя, инициация чекаута, фиксация снимка цен из `Catalog`, оркестрация распределённой транзакции между `Inventory` и `Payment` (резерв → авторизация оплаты → аллокация → списание → компенсации при сбое), публикация событий заказа в Kafka.

### Проекты и 4 хоста
- **Core:** `Order.Domain` (`Cart`, `CartLine`, `Order`, `OrderLine`, `OrderStatus`), `Order.Application` (Checkout, Cart handlers, Policies).
- **Infrastructure:** `Order.Persistence.Postgres`, `Order.Sagas` (`OrderSagaStateMachine`, `OrderSagaTimeoutWorker`), `Order.Messaging.Kafka`, `Order.CatalogClient`, `Order.Infrastructure`.
- **Hosts:**
  1. `Order.Host.Api` — HTTP API корзины и оформления/просмотра заказов.
  2. `Order.Host.Migrator` — миграции PostgreSQL (доменные таблицы + схема `order_saga`).
  3. `Order.Host.OutboxWorker` — публикация `outbox_messages` в Apache Kafka (партиционирование по `OrderId`, `enable.idempotence = true`).
  4. `Order.Host.SagaWorker` — MassTransit Saga State Machine + `OrderSagaTimeoutWorker` для дедлайнов шагов.

### Ключевые таблицы PostgreSQL
- `carts` и `cart_lines` — с уникальным индексом `uq_cart_lines_cart_id_product_id` и колонкой **`locked_by_order_id`** (**Semantic Lock**!).
- `orders`, `order_lines`, `order_saga_transitions` — состояние заказа, зафиксированные на момент чекаута цены и журнал переходов саги.
- `idempotency_keys(user_id, key)` — хранит **`request_fingerprint`** (SHA-256 канонического тела запроса) и сохранённый ответ.
- `reservation_outbox`, `outbox_messages`, `inbox_messages`, `processed_messages(source, message_id)`.
- Схема `order_saga` — состояние инстансов MassTransit-саги с колонками дедлайнов и **`CompensationVersion`**.

### Ключевые инженерные решения
1. **Семантическая блокировка корзины (`locked_by_order_id`):** как только начат чекаут, строки корзины блокируются конкретным `order_id`. Покупатель не может изменить количество товаров в корзине посреди оплаты, пока сага не завершится (успех → удаление строк, отмена → разблокировка).
2. **Строгая идемпотентность чекаута:** клиент передаёт `Idempotency-Key`.
   - Повтор с тем же `key` и тем же `request_fingerprint` → возвращается тот же `order_id` (без дублирования заказа и двойного списания!).
   - Повтор с тем же `key`, но **другим** составом корзины/параметрами (`fingerprint` не совпал) → **`409 Conflict`** (защита от случайного или злонамеренного переиспользования ключа).
3. **Защита от гонок компенсаций (`CompensationVersion`):** если ответ от шага пришёл слишком поздно, когда сага уже перешла к компенсации по таймауту, устаревший сигнал игнорируется или запускает дополнительную компенсацию, не ломая конечный статус заказа.
4. **Недоверие ценам с клиента:** `Order.CatalogClient` всегда запрашивает актуальную цену и статус видимости товара у `Catalog` на сервере перед фиксацией `order_lines`.

---

## 4. Сервис `Identity` — Авторитетный Домен Пользователей и Координатор Keycloak

**Путь:** `backend/services/Identity/`

### Зона ответственности (Bounded Context)
Единственный источник правды о доменных пользователях (`id`, `role`, `is_active`, `deleted_at`, `version`), аудите административных действий, привязках `identity_keycloak_links`, а также координатор двухфазной деактивации, согласованной реактивации и reconciliation с Keycloak.

### Проекты и 2 хоста
- **Core/Infra:** `Identity.Domain` (`User`, `Role`, `UserEvent`, `Email`, `RawPassword`), `Identity.Infrastructure` (Npgsql, миграции `001`–`012`, `IdentityLeasedOutbox`, `KeycloakAccountRevoker`, `IdentitySloMetricsSampler`).
- **Hosts:**
  1. `Identity.Host.Api` — Minimal API:
     - `GET /api/v1/users/me` (только через Token Exchange: `aud=identity-profile` + `azp` allowlist `catalog-api`, `support-api`).
     - Admin API (`aud=identity-api`): деактивация, реактивация, привязка `PUT /keycloak-link`, статусы операций, запуск одиночной и исторической сверки (`historical-deactivations`).
     - `GET /health/live`, `GET /health/ready`, внутренний `GET /metrics`.
     - **Никогда не хранит секрет `identity-revocation` и не ходит в Keycloak Admin REST!**
  2. `Identity.Host.Worker` — чистый `dotnet/runtime:10.0` (0 ссылок на ASP.NET Core):
     - `IdentityDeactivationWorker` (подтверждения барьера Catalog + Leased Outbox в RabbitMQ).
     - `KeycloakRevocationWorker` (отзыв online/offline-сессий, согласованная реактивация, сверка `pf_user_id` и `keycloak_disabled_drift`).

### Ключевые инженерные решения
1. **Двухбарьерная деактивация:** операция завершается (`completed_at`), только когда подтверждены **обе** независимые ветви — барьер записи Catalog (HMAC-подпись `OwnerBarrierProof`) **и** отзыв аккаунта/сессий в Keycloak.
2. **Взаимное исключение в БД и домене:** `CHECK`-ограничения (`ck_users_pending_deactivation`, `ck_users_pending_reactivation`) и детерминированная блокировка двух пользователей (`actorId.CompareTo(userId) < 0`) исключают deadlock и противоречивые состояния.
3. **Grace Window 30s при реактивации:** если деактивация шла с ретраями (`keycloak_attempts > 1`), реактивация ждёт `keycloak_revoked_at + 30s` (> 25s бюджета отзыва), исключая гонку с запоздалым `PUT enabled=false`.
4. **Политика дрейфа `keycloak_disabled_drift`:** ручное аварийное отключение пользователя в Keycloak никогда не «откатывается» автоматической сверкой.

---

## 5. Сервис `Inventory` — Складские остатки и Резервирование с TTL

**Путь:** `backend/services/Inventory/`

### Зона ответственности (Bounded Context)
Авторитетный учёт доступного и зарезервированного количества товаров (`quantity`, `reserved`), обработка команд саги заказа (`Reserve`, `Allocate`, `Release`) и автоматическое освобождение протухших резервов.

### Проекты и 1 хост
- `Inventory.Domain`, `Inventory.Application`, `Inventory.Infrastructure`, `Inventory.Worker` (`InventoryOrderSagaConsumer`).
- Сервис **не имеет публичного HTTP API** — всё взаимодействие с `Order` идёт асинхронно через сообщения саги, что полностью развязывает нагрузку чекаута от склада.

### Ключевые таблицы и инварианты PostgreSQL
- `inventory`:
  - `CHECK (quantity >= 0 AND reserved >= 0)`
  - **`CHECK (reserved <= quantity)`** — **железный инвариант на уровне БД**: невозможно продать в минус (overselling) даже при ошибке в коде!
- `reservations` + `reservation_lines`:
  - Статусы резерва: `active` → `allocated` (списано со склада при завершении) или `released` / `expired` (возврат `reserved` обратно в доступный остаток).
  - **Partial Index `ix_reservations_active_expires_at ON reservations (expires_at) WHERE status = 'active'`** — поиск истёкших резервов всегда сканирует только крошечное множество активных строк, игнорируя миллионы исторических записей.
- `inventory_audit_log`, `processed_messages`, `outbox_messages`, `inbox_messages`.

### Ключевые инженерные решения
1. **Защита от Deadlock при многопозиционном заказе:** перед захватом `SELECT ... FOR UPDATE` на таблице `inventory` список `ProductId` из заказа **всегда сортируется по возрастанию**. Если Заказ A покупает товары `[#10, #20]`, а Заказ B — `[#20, #10]`, обе транзакции захватывают сначала `#10`, затем `#20` — цикл ожидания невозможен.
2. **Идемпотентность всех команд саги:** повторный `Reserve` или `Release` с тем же `order_id`/`message_id` проверяется через `processed_messages` и текущее состояние резерва — двойного списания или двойного возврата остатка не происходит.

---

## 6. Сервис `Payment` — Платёжные авторизации (Hold / Capture / Void) и Сверка PSP

**Путь:** `backend/services/Payment/`

### Зона ответственности (Bounded Context)
Изоляция всей финансовой логики и взаимодействия с внешним платёжным провайдером (PSP): двухстадийная оплата (**Authorize/Hold** → **Capture** или **Void**), гарантированная защита от двойного списания и безопасное разрешение сетевых неопределённостей.

### Проекты и ключевые таблицы
- `Payment.Domain` (`PaymentAuthorization`, `PaymentAuthorizationStatus`, `PspCaptureOutcome`, `PaymentError`).
- `Payment.Infrastructure` (`PostgresPaymentAuthorizationStore`, миграции, PSP-адаптер).
- Таблица `payment_authorizations` содержит **три отдельных уникальных ключа идемпотентности**:
  1. `idempotency_key UNIQUE` — для операции `Authorize` (холд средств).
  2. `void_idempotency_key UNIQUE` — для операции `Void` (разморозка холда).
  3. `capture_idempotency_key UNIQUE` — для операции `Capture` (финальное списание денег).

### Главный финансовый инвариант: правило `PspCaptureOutcome.Unknown`
В распределённых платежах самая дорогая ошибка — **таймаут HTTP-запроса при `Capture`**: деньги могли **уже списаться** на стороне банка, но ответ потерялся в сети.

- **Что делают неправильно:** при таймауте `Capture` сразу отправляют в сагу `PaymentFailed` и отменяют заказ → клиент остался без товара, но списанные деньги ушли в банк!
- **Как сделано в `PaymentAuthorization`:**
  1. `Capture` — это **Pivot Transaction (точка невозврата)** всей саги заказа.
  2. При `PspCaptureOutcome.Unknown` агрегат переходит в специальный промежуточный статус **`capture_pending_reconciliation`** (а не в `Failed`!).
  3. Сага **не имеет права** запускать компенсацию/отмену, пока процесс сверки (`ReconcileCapture`) не получит от PSP однозначный финальный статус (`Captured` → завершаем заказ, либо `Declined/NotCaptured` → только тогда компенсируем).

---

## 7. Сервис `Support` — Тикеты, Голосовые (S3 + Whisper), Telegram и GDPR

**Путь:** `backend/services/Support/`

### Зона ответственности (Bounded Context)
Служба поддержки клиентов: тикеты и сообщения, канбан-доска операторов в реальном времени, приём голосовых сообщений через приватный S3/MinIO с расшифровкой через Whisper, двусторонняя интеграция с Telegram-ботом и GDPR-удаление персональных данных по событию Identity.

### Проекты и 2 хоста
- `Support.Domain`, `Support.Application`, `Support.Infrastructure`, `Support.Api`, `Support.Worker`.
- **Аутентификация (Шаг 9):** платформенный Keycloak OIDC (`aud=support-api`), загрузка актуального профиля/роли через `SupportKeycloakTokenExchange` (`support-api → identity-profile`) → `Identity /api/v1/users/me` (`SupportIdentityGateway`).

### Инфраструктура и ключевые инженерные решения
1. **PostgreSQL (схема `support`) + MassTransit EF Core Outbox/Inbox:** атомарная публикация доменных событий и дедупликация входящих сообщений прямо в транзакции EF Core.
2. **Realtime-доска через Redis:** `SupportBoardChangedConsumer` транслирует обновления тикетов в Redis-сигналы, чтобы операторские экраны обновлялись без тяжёлого поллинга PostgreSQL; там же хранятся краткоживущие `Telegram grants` для привязки бота.
3. **Асинхронная обработка голоса (`SupportVoiceWorker`):** HTTP/Telegram лишь загружает аудио в приватный бакет MinIO/S3 и создаёт задачу; тяжёлая транскрибация через Whisper выполняется в фоне, не блокируя API.
4. **Telegram-интеграция в 2 воркерах:** `SupportTelegramPollingWorker` читает входящие апдейты, а `SupportTelegramNotificationWorker` отправляет исходящие уведомления с ретраями и защитой от лимитов Telegram API.
5. **GDPR-анонимизация (`SupportIdentityDeletionWorker` + `DeleteSupportAudioConsumer`):** при получении `user.deleted.v1` от `Identity` сервис анонимизирует персональные поля пользователя в тикетах и асинхронно ставит гарантированные задачи на удаление всех приватных аудиофайлов этого пользователя из MinIO/S3.

---

## 8. Два сквозных межсервисных сценария (End-to-End)

### Сценарий A: Оформление заказа (Checkout → Saga → Read-Model)

```mermaid
sequenceDiagram
    autonumber
    participant Client as order-web
    participant OrderAPI as Order.Host.Api
    participant CatAPI as Catalog (gRPC/HTTP)
    participant Saga as Order.Host.SagaWorker
    participant Inv as Inventory.Worker
    participant Pay as Payment + PSP
    participant Kafka as Apache Kafka
    participant CatRM as Catalog.ReadModelWorker

    Client->>OrderAPI: POST /checkout (Idempotency-Key + Bearer JWT)
    OrderAPI->>OrderAPI: Проверка idempotency_keys(user_id, key) + request_fingerprint
    OrderAPI->>CatAPI: Запрос актуальных цен и видимости товаров
    CatAPI-->>OrderAPI: Котировки (цены + доступность)
    OrderAPI->>OrderAPI: TX: Semantic Lock cart_lines(locked_by_order_id)<br/>+ insert Order + insert Outbox
    OrderAPI-->>Client: 202 Accepted (order_id)

    OrderAPI->>Saga: CheckoutSubmitted
    Saga->>Inv: ReserveInventory (сортировка product_id!)
    Inv-->>Saga: InventoryReserved (CHECK reserved <= quantity)

    Saga->>Pay: AuthorizePayment (idempotency_key)
    Pay-->>Saga: PaymentAuthorized (Hold успешен)

    Saga->>Inv: AllocateInventory
    Inv-->>Saga: InventoryAllocated

    Note over Saga,Pay: Pivot Transaction (точка невозврата)
    Saga->>Pay: CapturePayment (capture_idempotency_key)
    alt PSP вернул Unknown (таймаут)
        Pay-->>Saga: CapturePendingReconciliation (НЕ отменяем!)
        Pay->>Pay: ReconcileCapture → сверка итогового статуса у PSP
    end
    Pay-->>Saga: PaymentCaptured

    Saga->>OrderAPI: OrderCompleted → разблокировка/очистка cart_lines
    OrderAPI->>Kafka: OrderOutboxWorker → order.completed (partition = OrderId)
    Kafka-->>CatRM: Обновление статистики/проекций Read-Model
```

### Сценарий B: Деактивация и удаление пользователя (Identity → Catalog + Keycloak + Support GDPR)

```mermaid
sequenceDiagram
    autonumber
    participant Admin as identity-admin-web
    participant IdAPI as Identity.Host.Api
    participant IdW as Identity.Host.Worker
    participant KC as Keycloak 26.8.2
    participant CatOwn as Catalog.OwnerWorker
    participant CatS as Catalog.SearchWorker
    participant SupDel as Support.DeletionWorker

    Admin->>IdAPI: PATCH /api/v1/users/{id}/deactivate
    IdAPI-->>Admin: 202 Accepted (pending_deactivation_id)

    par Барьер записи Catalog
        IdW->>CatOwn: user.deactivation_requested.v1
        CatOwn->>CatOwn: TX: Lock owner_read_model → is_active=false<br/>+ HMAC OwnerBarrierProof
        CatOwn-->>IdW: catalog.owner_write_barrier_committed.v1
    and Отзыв доступа в Keycloak
        IdW->>KC: Проверка pf_user_id → enabled=false → /logout → DELETE offline-sessions
    end

    IdW->>IdW: TX: Обе ветви готовы → user.deactivated.v1 в Outbox
    IdW->>CatS: user.deactivated.v1 → скрытие товаров владельца в OpenSearch

    Note over Admin,SupDel: При последующем удалении аккаунта (GDPR)
    Admin->>IdAPI: DELETE /api/v1/users/{id}
    IdW->>SupDel: user.deleted.v1
    SupDel->>SupDel: Анонимизация тикетов в PG + DeleteSupportAudioConsumer → очистка MinIO/S3
```

---

## 9. Вопросы для самопроверки и собеседования (System Design)

1. Почему в ProductsFlow для `Catalog` выбрана полиглотная архитектура (MS SQL Server + PostgreSQL + OpenSearch + Redis + MinIO), а для `Identity`, `Inventory` и `Payment` — один PostgreSQL?
2. Почему в системе одновременно используются **два брокера** — RabbitMQ и Apache Kafka? Какие сценарии лучше ложатся на каждый из них?
3. Зачем `Order` запрашивает цены у `Catalog` на сервере во время чекаута и сохраняет их в `order_lines`, вместо того чтобы ссылаться на цену товара в `Catalog`?
4. Как работают вместе **Semantic Lock** (`cart_lines.locked_by_order_id`) и **`idempotency_keys` + `request_fingerprint`** при двойном клике пользователя на кнопку «Оплатить»?
5. Объясните, как `Inventory` одновременно гарантирует защиту от overselling (`CHECK reserved <= quantity`), защиту от deadlock при многопозиционных заказах и быструю очистку истёкших резервов.
6. Почему в `Payment` при сетевом таймауте на шаге `Capture` (`PspCaptureOutcome.Unknown`) категорически запрещено автоматически отменять заказ и возвращать резерв?
7. Почему у `PaymentAuthorization` три отдельных `UNIQUE`-ключа идемпотентности (`Authorize`, `Void`, `Capture`), а не один `order_id`?
8. Почему `Support` загружает голосовые сообщения в приватный S3-бакет и обрабатывает их через `SupportVoiceWorker`, а удаление аудио при GDPR делает отдельным консюмером `DeleteSupportAudioConsumer`?
9. В чём архитектурная разница между координацией деактивации в `Identity` (двухбарьерная синхронно-асинхронная модель с HMAC-подтверждением) и оркестрацией заказа в `Order` (MassTransit Saga)?
10. Как обеспечивается изоляция отказов между сервисами: что продолжит работать в системе, если одновременно упадут OpenSearch, Whisper и Keycloak?
