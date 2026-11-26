# ProductsFlow.Kernel.Platform — Общие платформенные контракты и валидация

Платформенная библиотека строительных блоков для `Core/<Service>.Application` и инфраструктурных адаптеров микросервисов `ProductsFlow`. Не зависит от конкретных сервисов, ASP.NET Core, EF Core и брокеров сообщений (подключены только `ProductsFlow.Kernel.Domain` и `FluentValidation`).

---

## 1. Структура библиотеки

```text
libs/ProductsFlow.Kernel.Platform/
├── Cqrs/                                   # Контракты CQRS без MediatR
│   ├── ICommand.cs                         # Команда без тела ответа (UnitResult<DomainError>)
│   ├── ICommand.Generic.cs                 # Команда с ответом (Result<TResponse, DomainError>)
│   ├── IQuery.cs                           # Запрос (Result<TResponse, DomainError>)
│   ├── ICommandHandler.cs                  # ICommandHandler<TCommand> и ICommandHandler<TCommand, TResponse>
│   └── IQueryHandler.cs                    # IQueryHandler<TQuery, TResponse>
├── Validation/                             # Мост FluentValidation <-> Domain Value Objects (ТОЛЬКО в Application!)
│   ├── FluentValidationExtensions.cs       # MustBeValueObject(...) и WithDomainError(...) через CustomState
│   └── FluentValidationResultMapper.cs     # ValidationFailure[] -> DomainError / DomainErrorList
├── Http/                                   # Единые BFF-конверты и маппинг DomainError -> HTTP StatusCode
│   ├── ApiResponse.cs                      # { data, meta }
│   ├── ErrorResponse.cs / ErrorBody.cs / ErrorDetail.cs
│   └── ApiErrors.cs                        # StatusCode(ErrorType) и FromDomain(DomainError)
├── Outbox/                                 # Контракты Transactional Outbox / Inbox и фоновый OutboxPublisher
│   ├── Outbox.cs / OutboxMessage.cs / InboxMessage.cs
│   ├── ILeasedOutbox.cs / ITransactionalEventOutbox.cs
│   ├── IOutboxTransaction.cs / IOutboxTransactionFactory.cs / IOutboxTransport.cs
│   └── OutboxPublisher.cs
├── Messaging/                              # Абстракции топологии, ретраев, дедупликации и HMAC-барьера
│   ├── Topology.cs / ExchangeKind.cs / ITopologyChannel.cs
│   ├── IncomingEvent.cs / IIncomingDelivery.cs / MessageConsumer.cs / ConsumerRetry.cs / IRetryPublisher.cs
│   ├── CommandEnvelope.cs / CommandProcessor.cs / ICommandPublisher.cs / ICommandTransaction*.cs
│   └── OwnerBarrierProof.cs                # HMAC-SHA256 подтверждение барьера деактивации Catalog <-> Identity
├── EventSourcing/                          # Абстракции Event Store
│   ├── IEventStore.cs / EventStream.cs / EventStreamId.cs
│   └── PendingEvent.cs / RecordedEvent.cs / EventStoreErrors.cs
├── Pagination/                             # Keyset-курсоры и пагинация
│   ├── Cursor.cs / InvalidCursorException.cs
│   └── Page.cs / OffsetPage.cs / OffsetPageInfo.cs / Pagination.cs
└── Security/                               # Единая модель аутентифицированного актора и базовой авторизации
    ├── Actor.cs / ActorRole.cs
    └── ActorAuthorization.cs / ActorAuthorizationErrors.cs
```

---

## 2. Ключевые правила использования

1. **CQRS без `MediatR`:** каждый микросервис регистрирует `ICommandHandler<...>` / `IQueryHandler<...>` и оборачивает их 3-слойным конвейером декораторов `Scrutor` (`Logging → Metrics → Validation → Handler`) внутри `Core/<Service>.Application/Inject.cs`.
2. **Валидация живёт строго в `Application`:** `MustBeValueObject(...)`, `WithDomainError(...)` и `FluentValidationResultMapper` используются `Singleton`-валидаторами внутри `Validation*HandlerDecorator` в `Core/<Service>.Application`. В `Host.Api` валидаторы `FluentValidation` запрещены (контролируется `ArchitectureTests` во всех перенесённых сервисах: `Catalog`, `Order`, `Inventory`, `Identity`).
3. **Маппинг `ApiErrors.StatusCode(ErrorType)`:**
   - `ErrorType.Validation` / `ErrorType.Problem` → `400 Bad Request`
   - `ErrorType.Unauthorized` → `401 Unauthorized`
   - `ErrorType.Forbidden` → `403 Forbidden`
   - `ErrorType.NotFound` → `404 Not Found`
   - `ErrorType.Conflict` → `409 Conflict`
   - `ErrorType.Failure` → `500 Internal Server Error`
   - Множественные ошибки валидации (`DomainErrorList`) сериализуются с кодом `general_multiple_validation_errors` и массивом `details[]`.
