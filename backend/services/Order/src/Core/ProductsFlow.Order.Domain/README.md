# ProductsFlow.Order.Domain — Памятка слоя

Центральный, полностью изолированный **доменный слой** микросервиса `Order` — оркестратора саги оформления заказов (`PostgreSQL`, state-based агрегаты + Kafka-ready доменные события).

## Структура слоя

```text
ProductsFlow.Order.Domain/
├── Aggregates/
│   ├── Order.cs                      # State-based корень агрегата заказа (Entity<OrderId>, конечный автомат саги)
│   └── Cart.cs                       # State-based корень агрегата серверной корзины (Entity<CartId>, блокировки checkout)
├── DomainEvents/
│   ├── OrderDomainEvent.cs           # Абстрактный record (: IDomainEvent) с Kafka-метаданными (Topic, PartitionKey, IdempotencyKey)
│   └── OrderCompleted.cs             # order.completed.v1 (causation_id, total_amount, total_amount_kopecks, items)
├── Entities/
│   ├── OrderLine.cs                  # Дочерняя сущность строки заказа (Entity<OrderLineId>, Money в decimal)
│   └── CartLine.cs                   # Дочерняя сущность строки корзины (Entity<CartLineId>, LockedByOrderId)
├── Enums/
│   ├── OrderStatus.cs                # Обычный enum (4 Б): Pending | Completed | Cancelled | Expired | Failed
│   ├── SagaStep.cs                   # Обычный enum (4 Б): 8 этапов оркестрации и компенсации саги
│   ├── AuthorizationOutcome.cs       # Обычный enum (4 Б): Authorized | Declined | TimedOut
│   ├── ReleaseReason.cs              # Обычный enum (4 Б): Manual | Expired
│   ├── ReservationReleaseOutcome.cs  # Обычный enum (4 Б): CompensationCompleted | ExpiredLinesLocked | ExpiredLinesTaken | Ignored
│   ├── OrderFailureReason.cs         # Smart Enum (Enumeration): коды отказов + RequiresCompensation, IsCustomerInitiated
│   └── OrderEventType.cs             # Smart Enum (Enumeration): wire-имена + DefaultTopic (Kafka) + SchemaVersion
├── Errors/
│   ├── OrderErrors.cs                # Централизованные фабрики ошибок заказа с snake_case-кодами
│   └── CartErrors.cs                 # Централизованные фабрики ошибок корзины с snake_case-кодами
├── Repositories/
│   ├── IOrderRepository.cs           # Порт хранения/блокировки заказов (CancellationToken cancellationToken = default)
│   ├── ICartRepository.cs            # Порт хранения/блокировки корзин
│   ├── IIdempotencyKeyRepository.cs  # Порт ключей идемпотентности checkout
│   └── ISagaCommandOutboxRepository.cs # Порт исходящих команд саги
├── Services/
│   ├── CheckoutFingerprint.cs        # Детерминированный SHA-256 отпечаток корзины (StringBuilder + stackalloc, 0 System.Text.Json)
│   ├── OrderPricingService.cs        # Точный расчёт итогов в Money (decimal) и копейках (MidpointRounding.AwayFromZero)
│   └── OrderSagaTransitionPolicy.cs  # Stateless-политика допустимости отмены, компенсации и поздней авторизации
├── Snapshots/
│   ├── OrderState.cs                 # Неизменяемый снимок состояния Order для PostgreSQL (Snapshot / Reconstitute)
│   ├── CartState.cs                  # Неизменяемый снимок состояния Cart
│   └── CartLineState.cs              # Неизменяемый снимок строки корзины
├── UnitOfWork/
│   ├── ICartUnitOfWork.cs
│   ├── ICheckoutUnitOfWork.cs
│   ├── ICheckoutUnitOfWorkFactory.cs
│   └── IOrderCancellationUnitOfWork.cs
└── ValueObjects/
    ├── OrderId.cs                    # readonly record struct : IComparable<OrderId>
    ├── CartId.cs                     # readonly record struct : IComparable<CartId>
    ├── CustomerId.cs                 # readonly record struct : IComparable<CustomerId> (внешний ID без NewId())
    ├── OrderLineId.cs                # readonly record struct : IComparable<OrderLineId>
    ├── CartLineId.cs                 # readonly record struct : IComparable<CartLineId>
    ├── ProductId.cs                  # readonly record struct : IComparable<ProductId> (внешний ID без NewId())
    ├── PaymentAuthorizationId.cs     # readonly record struct : IComparable<PaymentAuthorizationId> (внешний ID без NewId())
    ├── LineQuantity.cs               # readonly record struct (> 0, checked Add с Result)
    ├── Money.cs                      # readonly record struct (decimal >= 0, FromKopecks / ToKopecks AwayFromZero, checked Add/Multiply)
    └── IdempotencyKeyRecord.cs       # Запись ключа идемпотентности checkout
```

## Правила и технические решения слоя

1. **Нулевые инфраструктурные и JSON-зависимости:** проект ссылается исключительно на `ProductsFlow.Kernel.Domain` (`CSharpFunctionalExtensions`). Никаких EF Core, Npgsql, ASP.NET Core, MassTransit, RabbitMQ, Confluent.Kafka, DI и даже `System.Text.Json` — запрет закреплён автоматическим архитектурным тестом `OrderArchitectureTests.DomainAssemblyHasZeroInfrastructureOrFrameworkDependencies`.
2. **State-based агрегаты вместо Event Sourcing:** `Order` и `Cart` осознанно остаются **state-based** агрегатами с `Snapshot()` / `Reconstitute(...)` и Transactional Outbox в PostgreSQL. Для `Order` история переходов саги хранится в `order_saga_transitions` и состоянии оркестратора, а не через event replay, что упрощает пессимистичную блокировку (`FOR UPDATE`) и координацию саги.
3. **Наследование от `CSharpFunctionalExtensions.Entity<TId>` и `readonly record struct` для VO:**
   - Корни агрегатов (`Order`, `Cart`) и дочерние сущности (`OrderLine`, `CartLine`) наследуют `Entity<TId>` — идентичность строго по типизированному ID (`OrderId`, `CartId`, `OrderLineId`, `CartLineId`).
   - Внутренние коллекции агрегатов хранятся как приватные `List<T>` и отдаются наружу только через `IReadOnlyList<T>` (`AsReadOnly()`).
   - Компактные VO реализованы как `readonly record struct` (0 байт заголовков кучи, 0 боксинга при сравнении, 0 защитных копий) с явной защитой от `default(T)` (`IsEmpty`).
   - Внешние идентификаторы (`CustomerId`, `ProductId`, `PaymentAuthorizationId`) намеренно **не имеют** метода `NewId()` — `Order` никогда не генерирует идентификаторы пользователей, товаров или авторизаций PSP.
4. **Точная денежная арифметика на `decimal` (`Money`):**
   - Цены строк и итоги заказа внутри домена вычисляются на 128-битном `decimal` (`Money`), а конвертация в целые копейки на границе БД/PSP (`OrderLine.CreateFromKopecks`, `Money.ToKopecks()`, `Order.AuthorizationAmountKopecks()`) выполняется явно по правилу `MidpointRounding.AwayFromZero` с `checked`-защитой от переполнения (`money_overflow`).
5. **Обычный `enum` по умолчанию + точечные Smart Enums (`Enumeration`):**
   - Простые перечисления без метаданных (`OrderStatus`, `SagaStep`, `AuthorizationOutcome`, `ReleaseReason`, `ReservationReleaseOutcome`) — обычные 4-байтные `enum`.
   - `OrderFailureReason` и `OrderEventType` реализованы на `Enumeration` (`Cache<TEnum>` + `FrozenDictionary` + `ImmutableArray`, O(1) `TryFromName` без рефлексии в рантайме), потому что несут устойчивые внешние коды, признаки компенсации (`RequiresCompensation`, `IsCustomerInitiated`) и Kafka-маршрутизацию (`DefaultTopic`, `SchemaVersion`).
6. **Явное время и детерминизм:**
   - В `Order.Domain` полностью отсутствует `DateTimeOffset.UtcNow` и `DateTime.UtcNow`. Все операции создания, добавления/возврата строк и публикации событий (`Order.Create`, `Order.ApplyCaptureResult`, `Cart.Create`, `Cart.AddLine`, `Cart.ReturnOrderLines`, `OrderCompleted`) принимают явный `DateTimeOffset` (источник — `TimeProvider` в Application/Infrastructure) и отклоняют `default(DateTimeOffset)` ошибкой `invalid_timestamp`.
7. **Kafka-ready доменные события без зависимости от клиента Kafka:**
   - Базовый `OrderDomainEvent` фиксирует метаданные для публикации из Transactional Outbox в Apache Kafka:
     - `Topic` (`productsflow.order.events.v1`),
     - `PartitionKey` = `OrderId.Value.ToString("D")` (строгий порядок всех событий одного заказа в одной партиции Kafka),
     - `IdempotencyKey` = `EventId.ToString("D")`,
     - `SchemaVersion` (`1`), `CausationId`, `OccurredOnUtc`.
   - В `OrderCompleted.ToPayload()` исправлена унаследованная опечатка `"caausation_id"` → `"causation_id"`.
8. **Zero-JSON `CheckoutFingerprint`:**
   - `Services/CheckoutFingerprint.cs` формирует каноническую строку через `StringBuilder` и хэширует её с `stackalloc byte[32]` + `SHA256.HashData` — 0 зависимостей от `System.Text.Json`, 0 боксинга `object[]`, 100% побайтовая совместимость SHA-256 с Python `json.dumps(..., separators=(",", ":"))`.

---

## Теоретическая основа слоя (DDD, Saga Orchestrator и .NET)

### 1. Границы агрегатов `Order` и `Cart`
- **`Cart`** отвечает за состав корзины покупателя и конкурентную блокировку строк на время оформления (`LockedByOrderId`). Две параллельные попытки checkout одного пользователя не могут одновременно закрепить одни и те же строки (`checkout_already_in_progress`, `line_locked`).
- **`Order`** отвечает за неизменяемый после резервирования состав оплачиваемых строк, денежные расчёты (`OrderPricingService`), конечный автомат этапов саги (`SagaStep`) и публикацию факта завершения (`OrderCompleted`).
- **`Cart` и `Order` — два отдельных агрегата**, потому что имеют разный жизненный цикл: корзина живёт долго и переживает много заказов, а заказ создаётся однажды и проходит линейную сагу с компенсациями. Их согласованность обеспечивается транзакцией checkout (блокировка строк корзины + создание заказа) и последующей координацией саги (частичный резерв, компенсация и возврат строк через `Cart.ReturnOrderLines`).

### 2. Конечный автомат оркестратора саги (`Order` + `OrderSagaTransitionPolicy`)
`Order` инкапсулирует инварианты саги, не допуская невалидных переходов при дубликатах, гонках и запоздалых сообщениях из брокера:
- **Прямой путь:** `AwaitingReservation` → `AwaitingAuthorization` → `AwaitingAllocation` → `AwaitingCapture` → `Captured` (`Status = Completed` + `OrderCompleted`).
- **Частичный резерв:** склад может подтвердить только часть товаров (`confirmedProductIds`). `Order.ApplyReservationResult` оставляет в заказе только подтверждённые строки, а `Cart.ResolvePartialReservation` удаляет их из корзины и разблокирует неподтверждённые с кодом `insufficient_stock`.
- **Точка невозврата (Pivot Transaction):** `OrderSagaTransitionPolicy.CanCancelOrExpire` разрешает `Cancel()` и `Expire()` только пока заказ в `Pending` и шаг саги — `AwaitingReservation`, `AwaitingAuthorization` или `AwaitingAllocation`. Как только начато списание (`AwaitingCapture`), отмена и истечение запрещены.
- **Гонка отмены во время резервирования:** если клиент вызвал `Cancel()` на этапе `AwaitingReservation`, заказ получает `Status = Cancelled`, оставаясь на `AwaitingReservation`. Если позже придёт положительный ответ склада, `ApplyReservationResult` переведёт сагу в `Compensating` для освобождения склада.
- **Поздняя авторизация (`RecordLateAuthorization`):** если заказ уже `Cancelled` или `Expired`, но от PSP пришла запоздалая авторизация, `Order` однократно сохраняет `PaymentAuthorizationId`, чтобы оркестратор мог отправить компенсационный `void`.

### 3. Почему `Order` — State-Based в PostgreSQL, а не Event Sourced
| Критерий | `Catalog` (Event Sourcing + SQL Server) | `Order` (State-Based + PostgreSQL) |
|---|---|---|
| **Источник истины** | Append-only `event_store` + проекция | Текущее состояние в `orders` / `order_lines` / `carts` + аудит `order_saga_transitions` |
| **Восстановление** | `FromHistory(events)` + `Evolve` | `Reconstitute(OrderState)` без повторной эмиссии событий |
| **Конкурентность** | Optimistic (`ExpectedVersion`) | Pessimistic (`SELECT ... FOR UPDATE`) внутри транзакции checkout/саги |
| **Внутренние коллекции** | Плоский `ProductStateData` (`readonly record struct`) | Приватный `List<OrderLine>` / `List<CartLine>` + `IReadOnlyList<T>` |
| **События наружу** | `EventSourcedAggregate` → Outbox → RabbitMQ | Ленивый `eventsBuffer` → `PullEvents()` → Outbox → Apache Kafka (`PartitionKey = OrderId`) |

---

## Конструкции C# и внутреннее устройство .NET в этом слое

1. **`sealed` на всех конкретных классах и рекордах:** девиртуализация вызовов (`Equals`, `GetHashCode`, `ToPayload`, `IDomainEvent`) и проверка типа по одному указателю `MethodTable*` в RyuJIT.
2. **`readonly record struct` для 9 VO (`OrderId`, `CartId`, `CustomerId`, `OrderLineId`, `CartLineId`, `ProductId`, `PaymentAuthorizationId`, `LineQuantity`, `Money`):**
   - 0 байт заголовков кучи SOH (`16 B` экономии на каждый экземпляр по сравнению с `class ValueObject`),
   - 0 боксинга при сравнении `==` и поиске в `HashSet<ProductId>`,
   - 0 защитных копий (defensive copies),
   - явная защита от `default(T)` через `IsEmpty` и валидацию в фабриках агрегатов и сущностей.
3. **`decimal` (128 бит) + `MidpointRounding.AwayFromZero` + `checked`:** точное десятичное представление рублей без артефактов IEEE 754 `double`, детерминированное округление копеек (`10.005m → 1001`, `10.015m → 1002`) и перехват переполнения через `DomainError` (`money_overflow`, `line_quantity_overflow`) вместо необработанного `OverflowException`.
4. **Ленивый `eventsBuffer` и `Array.Empty<OrderDomainEvent>()`:** при чтении и `Reconstitute(...)` агрегат `Order` не аллоцирует список событий (`eventsBuffer == null`); буфер создаётся с `capacity = 1` только в момент реального `ApplyCaptureResult`.
5. **Атомарная предпроверка в `Cart.ReturnOrderLines`:** перед изменением любых строк метод заранее проверяет возможное переполнение `LineQuantity.Add(...)` для всех возвращаемых позиций, поэтому при отказе (`quantity_overflow`) корзина остаётся без частичной мутации.
6. **Zero-alloc хэширование в `CheckoutFingerprint`:** `stackalloc byte[32]` размещает буфер SHA-256 на стеке потока (0 аллокаций массива `byte[]` в Gen 0), а `Convert.ToHexStringLower(hash)` формирует итоговый hex-отпечаток за одну аллокацию строки.
7. **`Enumeration` (`Cache<TEnum>` + `FrozenDictionary`):** потокобезопасная однократная инициализация статического кэша на тип без `lock` и без рефлексии в рантайме.
8. **Единый стиль параметров отмены:** во всех портах `Repositories/` и `UnitOfWork/` используется строго `CancellationToken cancellationToken = default` последним параметром (0 сокращений `ct`).
