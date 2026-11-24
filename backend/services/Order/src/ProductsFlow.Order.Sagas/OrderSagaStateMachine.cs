using System.Text.Json;
using MassTransit;
using ProductsFlow.Order.Contracts.Sagas;

namespace ProductsFlow.Order.Sagas;

/// <summary>
/// Оркестрирует резервирование, авторизацию, выделение и списание.
/// Компенсация завершается только после подтверждений освобождения товаров и отмены известной авторизации.
/// </summary>
public sealed class OrderSagaStateMachine : MassTransitStateMachine<OrderSagaState>
{
    private readonly OrderSagaOptions options;
    private readonly TimeProvider clock;

    /// <summary>
    /// Ожидает результат резервирования товаров.
    /// </summary>
    public State AwaitingReservation
    {
        get;
        private set;
    } = null!;

    /// <summary>
    /// Ожидает авторизацию платежа.
    /// </summary>
    public State AwaitingAuthorization
    {
        get;
        private set;
    } = null!;

    /// <summary>
    /// Ожидает выделение зарезервированных товаров.
    /// </summary>
    public State AwaitingAllocation
    {
        get;
        private set;
    } = null!;

    /// <summary>
    /// Ожидает подтверждение или сверку списания; автоматическая отмена запрещена.
    /// </summary>
    public State AwaitingCapture
    {
        get;
        private set;
    } = null!;

    /// <summary>
    /// Ожидает подтверждения компенсаций.
    /// </summary>
    public State Compensating
    {
        get;
        private set;
    } = null!;

    /// <summary>
    /// Заказ оплачен; запись сохраняется для дедупликации.
    /// </summary>
    public State Completed
    {
        get;
        private set;
    } = null!;

    /// <summary>
    /// Заказ отменён покупателем и ресурсы освобождены.
    /// </summary>
    public State Cancelled
    {
        get;
        private set;
    } = null!;

    /// <summary>
    /// Заказ завершён с ошибкой и ресурсы освобождены.
    /// </summary>
    public State Failed
    {
        get;
        private set;
    } = null!;

    /// <summary>
    /// Запрос запуска саги.
    /// </summary>
    public Event<StartOrderSaga> Started
    {
        get;
        private set;
    } = null!;

    /// <summary>
    /// Результат резервирования.
    /// </summary>
    public Event<OrderInventoryReserved> Reserved
    {
        get;
        private set;
    } = null!;

    /// <summary>
    /// Результат авторизации.
    /// </summary>
    public Event<OrderPaymentAuthorized> Authorized
    {
        get;
        private set;
    } = null!;

    /// <summary>
    /// Подтверждение выделения товаров.
    /// </summary>
    public Event<OrderInventoryAllocated> Allocated
    {
        get;
        private set;
    } = null!;

    /// <summary>
    /// Подтверждение списания.
    /// </summary>
    public Event<OrderPaymentCaptured> Captured
    {
        get;
        private set;
    } = null!;

    /// <summary>
    /// Результат сверки неизвестного списания.
    /// </summary>
    public Event<OrderCaptureReconciled> Reconciled
    {
        get;
        private set;
    } = null!;

    /// <summary>
    /// Подтверждение освобождения товаров.
    /// </summary>
    public Event<OrderInventoryReleased> Released
    {
        get;
        private set;
    } = null!;

    /// <summary>
    /// Подтверждение отмены авторизации.
    /// </summary>
    public Event<OrderPaymentVoided> Voided
    {
        get;
        private set;
    } = null!;

    /// <summary>
    /// Запрос отмены заказа.
    /// </summary>
    public Event<CancelOrderSaga> Cancel
    {
        get;
        private set;
    } = null!;

    /// <summary>
    /// Сохранённый таймаут текущего этапа.
    /// </summary>
    public Event<OrderSagaTimeout> TimedOut
    {
        get;
        private set;
    } = null!;

    /// <summary>
    /// Настраивает переходы, идемпотентные ответы и обработку поздних результатов.
    /// </summary>
    /// <param name="options">Параметры контекста или выполнения процесса.</param>
    /// <param name="clock">Источник текущего времени для сроков отправки и повторов.</param>
    public OrderSagaStateMachine(OrderSagaOptions options, TimeProvider clock)
    {
        this.options = options;
        this.clock = clock;
        InstanceState(state => state.CurrentState);
        Event(() => Started, e => e.CorrelateById(c => c.Message.CorrelationId));
        Event(() => Reserved, e =>
        {
            e.CorrelateById(c => c.Message.CorrelationId);
            e.OnMissingInstance(missing => missing.Fault());
        });
        Event(() => Authorized, e =>
        {
            e.CorrelateById(c => c.Message.CorrelationId);
            e.OnMissingInstance(missing => missing.Fault());
        });
        Event(() => Allocated, e =>
        {
            e.CorrelateById(c => c.Message.CorrelationId);
            e.OnMissingInstance(missing => missing.Fault());
        });
        Event(() => Captured, e =>
        {
            e.CorrelateById(c => c.Message.CorrelationId);
            e.OnMissingInstance(missing => missing.Fault());
        });
        Event(() => Reconciled, e =>
        {
            e.CorrelateById(c => c.Message.CorrelationId);
            e.OnMissingInstance(missing => missing.Fault());
        });
        Event(() => Released, e =>
        {
            e.CorrelateById(c => c.Message.CorrelationId);
            e.OnMissingInstance(missing => missing.Fault());
        });
        Event(() => Voided, e =>
        {
            e.CorrelateById(c => c.Message.CorrelationId);
            e.OnMissingInstance(missing => missing.Fault());
        });
        Event(() => Cancel, e =>
        {
            e.CorrelateById(c => c.Message.CorrelationId);
            e.OnMissingInstance(missing => missing.Fault());
        });
        Event(() => TimedOut, e =>
        {
            e.CorrelateById(c => c.Message.CorrelationId);
            e.OnMissingInstance(missing => missing.Fault());
        });

        Initially(When(Started)
            .Then(context => Initialize(context.Saga, context.Message))
            .ThenAsync(context => SendInventoryAsync(context, OrderSagaCommandKind.ReserveInventory,
                JsonSerializer.Deserialize<OrderSagaLine[]>(context.Saga.LinesJson)))
            .TransitionTo(AwaitingReservation));

        DuringAny(Ignore(Started));
        DuringAny(When(Reserved).IfElse(context => context.Saga.CurrentState == AwaitingReservation.Name,
            active => active.Then(context => ApplyReservation(context.Saga, context.Message))
                .IfElse(context => context.Saga.AmountKopecks > 0,
                    available => available
                        .Publish(context => Command(context.Saga, OrderSagaCommandKind.AuthorizePayment))
                        .Then(context => context.Saga.PaymentMethodToken = null).TransitionTo(AwaitingAuthorization),
                    empty => empty.Then(context => Finish(context.Saga, "NO_ITEMS_AVAILABLE"))
                        .Publish(context =>
                            new OrderSagaFinished(context.Saga.CorrelationId, false, context.Saga.FailureReason))
                        .TransitionTo(Failed)),
            late => late.If(context => IsCompensation(context.Saga) && context.Message.ConfirmedProductIds.Length > 0,
                release => release.Then(context =>
                    {
                        context.Saga.CompensationVersion = checked(context.Saga.CompensationVersion + 1);
                        context.Saga.ReleaseConfirmed = false;
                        Reopen(context.Saga);
                    })
                    .ThenAsync(context => SendInventoryAsync(context, OrderSagaCommandKind.ReleaseInventory))
                    .TransitionTo(Compensating))));

        DuringAny(When(Authorized).IfElse(context => context.Saga.CurrentState == AwaitingAuthorization.Name,
            active => active.IfElse(context => context.Message.AuthorizationId is { } id && id != Guid.Empty,
                accepted => accepted.Then(context =>
                    {
                        context.Saga.AuthorizationId = context.Message.AuthorizationId;
                        context.Saga.VoidConfirmed = false;
                        RenewDeadline(context.Saga);
                    })
                    .ThenAsync(context => SendInventoryAsync(context, OrderSagaCommandKind.AllocateInventory))
                    .TransitionTo(AwaitingAllocation),
                rejected => rejected.Then(context =>
                    {
                        context.Saga.FailureReason = "PAYMENT_DECLINED";
                        Reopen(context.Saga);
                    })
                    .ThenAsync(context => SendInventoryAsync(context, OrderSagaCommandKind.ReleaseInventory))
                    .TransitionTo(Compensating)),
            late => late.If(context => IsCompensation(context.Saga) && context.Saga.AuthorizationId is null
                                                                    && context.Message.AuthorizationId is { } id &&
                                                                    id != Guid.Empty,
                compensate => compensate.Then(context =>
                    {
                        context.Saga.AuthorizationId = context.Message.AuthorizationId;
                        context.Saga.VoidConfirmed = false;
                        Reopen(context.Saga);
                    }).Publish(context => Command(context.Saga, OrderSagaCommandKind.VoidPayment))
                    .TransitionTo(Compensating))));

        DuringAny(When(Allocated).IfElse(context => context.Saga.CurrentState == AwaitingAllocation.Name,
            active => active.Then(context => RenewDeadline(context.Saga))
                .Publish(context => Command(context.Saga, OrderSagaCommandKind.CapturePayment))
                .TransitionTo(AwaitingCapture),
            late => late.If(context => IsCompensation(context.Saga), compensate => compensate
                .Then(context =>
                {
                    context.Saga.CompensationVersion = checked(context.Saga.CompensationVersion + 1);
                    context.Saga.ReleaseConfirmed = false;
                    Reopen(context.Saga);
                })
                .ThenAsync(context => SendInventoryAsync(context, OrderSagaCommandKind.ReleaseInventory))
                .TransitionTo(Compensating))));

        DuringAny(When(Captured).If(context => context.Saga.CurrentState == AwaitingCapture.Name
                                               && context.Saga.AuthorizationId == context.Message.AuthorizationId,
            complete => complete.Then(context => Finish(context.Saga, null))
                .Publish(context => new OrderSagaFinished(context.Saga.CorrelationId, true, null))
                .TransitionTo(Completed)));

        DuringAny(When(Reconciled).If(context => context.Saga.CurrentState == AwaitingCapture.Name
                                                 && context.Saga.AuthorizationId == context.Message.AuthorizationId,
            reconcile => reconcile.IfElse(context => context.Message.Outcome == CaptureReconciliationOutcome.Captured,
                complete => complete.Then(context => Finish(context.Saga, null))
                    .Publish(context => new OrderSagaFinished(context.Saga.CorrelationId, true, null))
                    .TransitionTo(Completed),
                unresolved => unresolved.IfElse(
                    context => context.Message.Outcome == CaptureReconciliationOutcome.NotCaptured,
                    compensate => compensate.Then(context =>
                        {
                            context.Saga.FailureReason = "CAPTURE_NOT_COMPLETED";
                            Reopen(context.Saga);
                        })
                        .ThenAsync(context => PublishCompensation(context)).TransitionTo(Compensating),
                    unknown => unknown.Then(context => RenewDeadline(context.Saga))))));

        DuringAny(When(Released).If(context => context.Saga.CurrentState == Compensating.Name
                                               && context.Message.CompensationVersion ==
                                               context.Saga.CompensationVersion,
            release => CompleteCompensation(release.Then(context => context.Saga.ReleaseConfirmed = true))));
        DuringAny(When(Voided).If(context => context.Saga.CurrentState == Compensating.Name
                                             && context.Saga.AuthorizationId == context.Message.AuthorizationId,
            cancel => CompleteCompensation(cancel.Then(context => context.Saga.VoidConfirmed = true))));

        DuringAny(When(Cancel).If(context => CanCancel(context.Saga), cancel => cancel
            .Then(context =>
            {
                context.Saga.CancelRequested = true;
                context.Saga.FailureReason = "CANCELLED_BY_CUSTOMER";
                Reopen(context.Saga);
            })
            .ThenAsync(context => PublishCompensation(context))
            .TransitionTo(Compensating)));

        DuringAny(When(TimedOut)
            .If(context => !context.Saga.IsTerminal && context.Message.TimeoutId == context.Saga.TimeoutId
                                                    && context.Saga.DeadlineUtc <= clock.GetUtcNow().UtcDateTime,
                timeout => timeout.IfElse(context => context.Saga.CurrentState == AwaitingCapture.Name,
                    reconcile => reconcile
                        .Publish(context => Command(context.Saga, OrderSagaCommandKind.ReconcileCapture))
                        .Then(context => RenewDeadline(context.Saga)),
                    compensate => compensate.Then(context =>
                        {
                            context.Saga.FailureReason ??= "SAGA_TIMED_OUT";
                            Reopen(context.Saga);
                        })
                        .ThenAsync(context => PublishCompensation(context)).TransitionTo(Compensating))));
    }

    /// <summary>
    /// Проверяет входные позиции и сохраняет снимок, необходимый для частичного резервирования.
    /// </summary>
    private void Initialize(OrderSagaState state, StartOrderSaga message)
    {
        if (message.CorrelationId == Guid.Empty || message.Lines.Length == 0 ||
            string.IsNullOrWhiteSpace(message.PaymentMethodToken)
            || message.Lines.Any(line =>
                line.ProductId == Guid.Empty || line.Quantity <= 0 || line.UnitPriceKopecks <= 0)
            || message.Lines.Select(line => line.ProductId).Distinct().Count() != message.Lines.Length)
        {
            throw new ArgumentException(
                "The order must contain unique products, positive quantities and prices, and a payment token.");
        }

        state.LinesJson = JsonSerializer.Serialize(message.Lines);
        state.PaymentMethodToken = message.PaymentMethodToken;
        RenewDeadline(state);
    }

    /// <summary>
    /// Пересчитывает сумму только по подтверждённым товарам; повторная обработка не увеличивает сумму.
    /// </summary>
    private void ApplyReservation(OrderSagaState state, OrderInventoryReserved message)
    {
        var confirmed = message.ConfirmedProductIds.ToHashSet();
        var lines = JsonSerializer.Deserialize<OrderSagaLine[]>(state.LinesJson)!;
        state.AmountKopecks = lines.Where(line => confirmed.Contains(line.ProductId))
            .Aggregate(0L, (sum, line) => checked(sum + checked(line.Quantity * line.UnitPriceKopecks)));
        state.LinesJson = "[]";
        RenewDeadline(state);
    }

    /// <summary>
    /// Записывает новую версию таймера, делая уже доставляемые старые сообщения безопасными.
    /// </summary>
    private void RenewDeadline(OrderSagaState state)
    {
        state.DeadlineUtc = clock.GetUtcNow().UtcDateTime + options.OperationTimeout;
        state.TimeoutId = Guid.NewGuid();
        state.TimeoutDispatched = false;
    }

    /// <summary>
    /// Возобновляет компенсацию при позднем ответе участника.
    /// </summary>
    private void Reopen(OrderSagaState state)
    {
        state.IsTerminal = false;
        state.PaymentMethodToken = null;
        state.LinesJson = "[]";
        RenewDeadline(state);
    }

    /// <summary>
    /// Завершает основной процесс, сохраняя запись для поздних сообщений.
    /// </summary>
    private static void Finish(OrderSagaState state, string? reason)
    {
        state.IsTerminal = true;
        state.FailureReason = reason;
        state.PaymentMethodToken = null;
        state.LinesJson = "[]";
    }

    /// <summary>
    /// Определяет, нужно ли компенсировать поздний положительный ответ.
    /// </summary>
    private bool IsCompensation(OrderSagaState state) => state.CurrentState == Compensating.Name
                                                         || state.CurrentState == Cancelled.Name ||
                                                         state.CurrentState == Failed.Name;

    /// <summary>
    /// Отмена допустима до начала списания; неизвестное списание требует сверки.
    /// </summary>
    private bool CanCancel(OrderSagaState state) => state.CurrentState == AwaitingReservation.Name
                                                    || state.CurrentState == AwaitingAuthorization.Name ||
                                                    state.CurrentState == AwaitingAllocation.Name;

    /// <summary>
    /// Создаёт команду с неизменным идентификатором корреляции.
    /// </summary>
    private static OrderSagaCommand Command(OrderSagaState state, OrderSagaCommandKind kind) =>
        new(state.CorrelationId, kind, null, state.AmountKopecks, state.PaymentMethodToken, state.AuthorizationId,
            state.CompensationVersion);

    /// <summary>
    /// Записывает складскую команду в outbox с адресом постоянной очереди Inventory.
    /// </summary>
    private static async Task SendInventoryAsync<T>(BehaviorContext<OrderSagaState, T> context,
        OrderSagaCommandKind kind, OrderSagaLine[]? lines = null) where T : class
    {
        var endpoint = await context.GetSendEndpoint(new Uri($"queue:{OrderInventoryCommand.QueueName}"));
        await endpoint.Send(new OrderInventoryCommand(
            context.Saga.CorrelationId, kind, lines, context.Saga.CompensationVersion), context.CancellationToken);
    }

    /// <summary>
    /// Публикует необходимые компенсации в transactional outbox текущего consume scope.
    /// </summary>
    private static async Task PublishCompensation<T>(BehaviorContext<OrderSagaState, T> context) where T : class
    {
        if (!context.Saga.ReleaseConfirmed)
        {
            await SendInventoryAsync(context, OrderSagaCommandKind.ReleaseInventory);
        }

        if (context.Saga.AuthorizationId is not null && !context.Saga.VoidConfirmed)
        {
            await context.Publish(Command(context.Saga, OrderSagaCommandKind.VoidPayment));
        }
    }

    /// <summary>
    /// Ожидает оба подтверждения перед публикацией итогового результата.
    /// </summary>
    private EventActivityBinder<OrderSagaState, T> CompleteCompensation<T>(
        EventActivityBinder<OrderSagaState, T> binder) where T : class =>
        binder.If(context => context.Saga.ReleaseConfirmed && context.Saga.VoidConfirmed,
            finished => finished.Then(context => Finish(context.Saga, context.Saga.FailureReason))
                .Publish(context =>
                    new OrderSagaFinished(context.Saga.CorrelationId, false, context.Saga.FailureReason))
                .IfElse(context => context.Saga.CancelRequested, cancelled => cancelled.TransitionTo(Cancelled),
                    failed => failed.TransitionTo(Failed)));
}
