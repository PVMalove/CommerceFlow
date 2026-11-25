# ProductsFlow.Order.Application — Памятка слоя

Прикладной слой (**Use Cases / CQRS**) микросервиса `Order` — оркестратора саги оформления заказов (`PostgreSQL`, state-based агрегаты + Kafka-ready события). Координирует авторизацию, валидацию на границе входа (`FluentValidation`), 3-слойный конвейер декораторов `Scrutor` без `MediatR`, границы транзакций и 4 прикладных среза (`Checkout`, `Cart`, `Orders`, `Sagas`).

## Структура слоя

```text
ProductsFlow.Order.Application/
├── Inject.cs                                      # Модульная DI-регистрация (4 среза + AddOrderAllUseCases) + Scrutor Decorate
├── Abstractions/
│   ├── ICheckoutQuoteProvider.cs                  # Получение авторитетной цены из Catalog
│   ├── ICheckoutTransaction.cs                    # Общая транзакция checkout + StartOrderSaga outbox
│   └── ICheckoutTransactionFactory.cs             # Фабрика транзакций checkout
├── Authorization/
│   └── OrderAuthorizer.cs                         # Проверка владельца заказа или роли Admin (order_forbidden)
├── Errors/
│   └── OrderApplicationErrors.cs                  # Централизованные snake_case-ошибки (Cart, Order, Saga)
├── Views/
│   ├── OrderView.cs / OrderLineView.cs            # Представление заказа (decimal UnitPrice/TotalAmount + long Kopecks)
│   ├── OrderViewMapper.cs                         # Проектор Order -> OrderView
│   ├── CartView.cs / CartLineView.cs              # Представление серверной корзины
│   └── CartViewMapper.cs                          # Проектор Cart -> CartView (включая Empty)
├── Decorators/                                    # 3-слойный конвейер Scrutor: Logging -> Metrics -> Validation -> Handler
│   ├── OrderApplicationLog.cs                     # [LoggerMessage] Source Generator (EventId 4101..4104, 0 боксинга, без токенов)
│   ├── OrderApplicationMetrics.cs                 # Meter("ProductsFlow.Order.Application") + TagList на стеке
│   ├── Validation{Command,UnitCommand,Query}HandlerDecorator.cs
│   ├── Metrics{Command,UnitCommand,Query}HandlerDecorator.cs
│   └── Logging{Command,UnitCommand,Query}HandlerDecorator.cs
├── Checkout/
│   ├── CheckoutCommand.cs                         # ICommand<OrderView> (безопасный ToString() без токенов)
│   ├── CheckoutCommandValidator.cs                # Singleton FluentValidation
│   ├── CheckoutCommandHandler.cs                  # ICommandHandler<CheckoutCommand, OrderView>
│   └── CheckoutErrors.cs                          # Устойчивые коды контракта checkout
├── Cart/
│   ├── Commands/                                  # AddCartLine, UpdateCartLineQuantity, RemoveCartLine (+ Validators)
│   └── Queries/                                   # GetCart (+ Validator)
├── Orders/
│   ├── Queries/                                   # GetOrder (+ Validator, OrderAuthorizer)
│   └── Commands/                                  # CancelOrder (+ Validator, Pivot AwaitingCapture, release/void outbox)
└── Sagas/
    └── Commands/                                  # 5 координаторов саги (+ Validators):
        ├── ApplyReservationResult*                # Частичный резерв, обновление Cart, компенсация после Cancel
        ├── ApplyAuthorizationResult*              # Авторизация PSP, Allocate / Release / LateAuthorization -> Void
        ├── ApplyAllocationResult*                 # Pivot Transaction -> AwaitingCapture + payment.capture.v1
        ├── ApplyCaptureResult*                    # Завершение заказа + Kafka-ready OrderCompleted (PartitionKey = OrderId)
        └── ApplyReservationRelease*               # Освобождение/истечение резерва + возврат строк в корзину
```

## Жёсткие правила слоя

1. **Строгое направление зависимостей (DIP):** проект ссылается только на `ProductsFlow.Order.Domain`, `ProductsFlow.Order.Contracts`, `ProductsFlow.Kernel.Platform`, `Scrutor` и абстракции `Microsoft.Extensions.Logging` / `DependencyInjection`. Запрещены любые ссылки на `MediatR`, `Infrastructure.*`, EF Core, Npgsql, ASP.NET Core, MassTransit, RabbitMQ, Confluent.Kafka и OpenTelemetry SDK (закреплено в `OrderApplicationDependencyInjectionTests` и `OrderArchitectureTests`).
2. **CQRS без `MediatR`:**
   - Каждый сценарий реализует `ICommandHandler<TCommand>`, `ICommandHandler<TCommand, TResponse>` или `IQueryHandler<TQuery, TResponse>` из `ProductsFlow.Kernel.Platform.Cqrs`.
   - Метод обработчика строго называется **`Handle`** (без суффикса `Async`), а последний параметр — **обязательный `CancellationToken cancellationToken`** (без `= default`).
   - Сквозные задачи собираются через `Scrutor` в `Inject.cs` в порядке **`Logging → Metrics → Validation → Handler`** один раз при старте приложения (0 рефлексии и 0 `ConcurrentDictionary`-диспетчеризации на каждый запрос).
3. **Правильная DDD-интеграция `FluentValidation`:**
   - Все 12 валидаторов автоматически регистрируются как **`Singleton`** (`AbstractValidator<T>` компилирует Expression Trees один раз в конструкторе).
   - Для полей с доменными VO правила делегируются напрямую через **`MustBeValueObject(...)`** (`OrderId.Create`, `ProductId.Create`, `CartLineId.Create`, `PaymentAuthorizationId.Create`, `LineQuantity.Create`) — 0 дублирования бизнес-инвариантов.
   - Прикладные ограничения привязываются к `DomainError` через **`WithDomainError(...)`** (передаётся через `ValidationFailure.CustomState`, без сериализации в строки).
   - Валидатор выполняется синхронно в `Validation*HandlerDecorator` **до открытия транзакции БД и до обращения к Catalog** без аллокации async state machine и списка ошибок на валидных данных.
4. **Безопасность и телеметрия с низкой кардинальностью:**
   - `OrderApplicationLog` использует `[LoggerMessage]` и никогда не логирует `BearerToken`, `PaymentMethodToken` и `IdempotencyKey`; у `CheckoutCommand` переопределён безопасный `ToString()`.
   - `OrderApplicationMetrics` использует `System.Diagnostics.Metrics.Meter` (`order.cqrs.requests`, `order.cqrs.duration_ms`) и значимый `TagList` на стеке только с низкокардинальными тегами (`handler`, `kind`, `outcome`, `error_type` — без `order_id` и `user_id`!).
5. **Модульная регистрация в `Inject.cs`:**
   - `AddOrderApplication()` — общая инфраструктура + `CheckoutCommand` (достаточно для базового API и `AddOrderCheckout`);
   - `AddOrderCartUseCases()` — 4 сценария корзины;
   - `AddOrderManagementUseCases()` — `GetOrder` и `CancelOrder`;
   - `AddOrderSagaCoordinationUseCases()` — 5 обработчиков этапов саги для `Host.SagaWorker`;
   - `AddOrderAllUseCases()` — все 12 сценариев целиком.

---

## Архитектурные особенности оркестратора саги в `Order.Application`

### 1. Граница транзакции в `CheckoutCommandHandler` vs остальных сценариях
- В `GetCart`, `GetOrder`, `AddCartLine`, `UpdateCartLineQuantity`, `RemoveCartLine`, `CancelOrder` и всех 5 обработчиках `Sagas/Commands/*` **отсутствует сетевой I/O внутри транзакции БД** — транзакция PostgreSQL держится миллисекунды, а внешние команды (склад, PSP) и Kafka-события (`OrderCompleted`) записываются в Transactional Outbox и доставляются асинхронно воркерами.
- В `CheckoutCommandHandler` осознанно сохранена блокировка корзины (`GetLockedForUserAsync`) на время проверки ключа идемпотентности и котировок `ICheckoutQuoteProvider`: это гарантирует строгий контракт дедупликации под конкурентной нагрузкой (при двух одновременных запросах с одним `IdempotencyKey` второй ждёт фиксации первого и возвращает созданный заказ **без повторного запроса цены в `Catalog`**, проверяется `CheckoutSagaIntegrationTests`).

### 2. Идемпотентность обработчиков саги при at-least-once доставке
В распределённой системе с брокерами (RabbitMQ / Apache Kafka) сообщения могут доставляться повторно или не по порядку. Поэтому все 5 обработчиков `Sagas/Commands/*`:
- блокируют агрегат заказа `GetLockedByIdAsync` внутри локальной транзакции PostgreSQL;
- делегируют проверку допустимости перехода доменному агрегату `Order` и политике `OrderSagaTransitionPolicy`;
- при повторном/устаревшем сообщении не мутируют состояние и не ставят дубликаты команд в outbox, возвращая актуальный `OrderView`;
- при **поздней авторизации** (`ApplyAuthorizationResultCommandHandler`) после отмены или истечения заказа однократно вызывают `order.RecordLateAuthorization(...)` и ставят компенсационный `payment.void.v1` в outbox;
- при финальном списании (`ApplyCaptureResultCommandHandler`) передают явное время `clock.GetUtcNow()`, порождая Kafka-ready `OrderCompleted` (`Topic = "productsflow.order.events.v1"`, `PartitionKey = OrderId`) в той же транзакции PostgreSQL, что и обновление `orders`.
