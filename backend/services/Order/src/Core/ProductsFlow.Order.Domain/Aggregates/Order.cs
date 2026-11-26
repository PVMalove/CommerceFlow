using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Order.Domain.DomainEvents;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Enums;
using ProductsFlow.Order.Domain.Errors;
using ProductsFlow.Order.Domain.Services;
using ProductsFlow.Order.Domain.Snapshots;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.Aggregates;

// Pure state-based aggregate: persistence, PostgreSQL transaction and Kafka/outbox publishing belong to the caller.
/// <summary>
/// Корень state-based агрегата заказа на базе <see cref="Entity{TId}"/>.
/// Инкапсулирует оплачиваемые товарные строки, денежные расчёты на <see cref="Money"/> (<see cref="decimal"/>),
/// конечный автомат переходов оркестратора саги, компенсацию, позднюю авторизацию и Kafka-ready доменные события.
/// </summary>
public sealed class Order : Entity<OrderId>
{
    private List<OrderLine> lines;
    private List<OrderDomainEvent>? eventsBuffer;

    private Order(OrderId id, CustomerId userId, List<OrderLine> lines, DateTimeOffset createdAtUtc)
        : base(id)
    {
        UserId = userId;
        CreatedAtUtc = createdAtUtc.ToUniversalTime();
        this.lines = lines;
    }

    /// <summary>
    /// Строго типизированный идентификатор покупателя.
    /// </summary>
    public CustomerId UserId
    {
        get;
    }

    /// <summary>
    /// Явно зафиксированное время создания заказа в UTC.
    /// </summary>
    public DateTimeOffset CreatedAtUtc
    {
        get;
    }

    /// <summary>
    /// Текущее состояние жизненного цикла заказа.
    /// </summary>
    public OrderStatus Status
    {
        get;
        private set;
    } = OrderStatus.Pending;

    /// <summary>
    /// Текущий этап оркестрации саги оформления.
    /// </summary>
    public SagaStep Step
    {
        get;
        private set;
    } = SagaStep.AwaitingReservation;

    /// <summary>
    /// Строковый код причины неуспешного завершения, отмены или истечения заказа; <c>null</c>, если заказ успешен или в работе.
    /// </summary>
    public string? FailureReason
    {
        get;
        private set;
    }

    /// <summary>
    /// Типизированная причина завершения заказа (<see cref="OrderFailureReason"/>), если код известен домену.
    /// </summary>
    public OrderFailureReason? FailureReasonKind =>
        OrderFailureReason.TryFromName(FailureReason, out var reason) ? reason : null;

    /// <summary>
    /// Строго типизированный идентификатор известной платёжной авторизации PSP либо <c>null</c>.
    /// </summary>
    public PaymentAuthorizationId? PaymentAuthorizationId
    {
        get;
        private set;
    }

    /// <summary>
    /// Оплачиваемые товарные строки заказа, доступные только для чтения.
    /// </summary>
    public IReadOnlyList<OrderLine> Lines => lines.AsReadOnly();

    /// <summary>
    /// Накопленные Kafka-ready доменные события; чтение не очищает буфер и не аллоцирует пустой список.
    /// </summary>
    public IReadOnlyList<OrderDomainEvent> Events =>
        eventsBuffer is { Count: > 0 } ? eventsBuffer.AsReadOnly() : Array.Empty<OrderDomainEvent>();

    /// <summary>
    /// Возвращает снимок накопленных событий и очищает внутренний буфер агрегата.
    /// </summary>
    /// <returns>Массив накопленных событий либо пустой массив без лишних аллокаций.</returns>
    public IReadOnlyList<OrderDomainEvent> PullEvents()
    {
        if (eventsBuffer is null || eventsBuffer.Count == 0)
        {
            return Array.Empty<OrderDomainEvent>();
        }

        var pulled = eventsBuffer.ToArray();
        eventsBuffer.Clear();
        return pulled;
    }

    /// <summary>
    /// Создаёт новый заказ на этапе ожидания резервирования с проверкой идентификаторов, уникальности строк и явного времени.
    /// </summary>
    /// <param name="id">Непустой идентификатор заказа.</param>
    /// <param name="userId">Непустой идентификатор покупателя.</param>
    /// <param name="lines">Непустой набор уникальных строк заказа.</param>
    /// <param name="createdAtUtc">Явная временная метка создания заказа (не <c>default</c>).</param>
    /// <returns>Новый агрегат заказа либо доменная ошибка валидации.</returns>
    public static Result<Order, DomainError> Create(
        OrderId id,
        CustomerId userId,
        IEnumerable<OrderLine>? lines,
        DateTimeOffset createdAtUtc)
    {
        if (createdAtUtc == default)
        {
            return Result.Failure<Order, DomainError>(OrderErrors.InvalidTimestamp());
        }

        var snapshot = lines?.ToList();
        if (id.IsEmpty || userId.IsEmpty || snapshot is null || snapshot.Count == 0)
        {
            return Result.Failure<Order, DomainError>(OrderErrors.InvalidOrder());
        }

        var seenLineIds = new HashSet<OrderLineId>(snapshot.Count);
        var seenProductIds = new HashSet<ProductId>(snapshot.Count);
        for (var index = 0; index < snapshot.Count; index++)
        {
            var line = snapshot[index];
            if (line is null
                || !seenLineIds.Add(line.Id)
                || !seenProductIds.Add(line.ProductId))
            {
                return Result.Failure<Order, DomainError>(OrderErrors.InvalidOrder());
            }
        }

        return Result.Success<Order, DomainError>(new Order(id, userId, snapshot, createdAtUtc));
    }

    // Previously emitted events must not be emitted again when loading an aggregate from PostgreSQL.
    /// <summary>
    /// Восстанавливает агрегат из доверенного снимка PostgreSQL без повторного порождения доменных событий.
    /// </summary>
    /// <param name="state">Доверенный снимок сохранённого состояния агрегата.</param>
    /// <returns>Восстановленный агрегат без накопленных событий.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="state"/> равен <c>null</c>.</exception>
    public static Order Reconstitute(OrderState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        return new Order(state.Id, state.UserId, state.Lines.ToList(), state.CreatedAtUtc)
        {
            Status = state.Status,
            Step = state.Step,
            FailureReason = state.FailureReason,
            PaymentAuthorizationId = state.PaymentAuthorizationId
        };
    }

    /// <summary>
    /// Возвращает неизменяемый снимок состояния агрегата для сохранения в PostgreSQL.
    /// </summary>
    /// <returns>Снимок текущих полей; создание снимка не очищает накопленные события.</returns>
    public OrderState Snapshot() => new(
        Id,
        UserId,
        Status,
        Step,
        lines.ToArray(),
        FailureReason,
        CreatedAtUtc,
        PaymentAuthorizationId);

    /// <summary>
    /// Вычисляет точную итоговую стоимость заказа в рублях (<see cref="Money"/>) с защитой от переполнения.
    /// </summary>
    /// <returns>Итоговая сумма заказа либо ошибка <c>money_overflow</c>.</returns>
    public Result<Money, DomainError> CalculateTotalAmount() =>
        OrderPricingService.CalculateTotal(lines);

    /// <summary>
    /// Вычисляет итоговую сумму авторизации в целых копейках (<see cref="MidpointRounding.AwayFromZero"/>) для PSP.
    /// </summary>
    /// <returns>Итоговая сумма в копейках либо ошибка <c>money_overflow</c>.</returns>
    public Result<long, DomainError> AuthorizationAmountKopecks() =>
        OrderPricingService.CalculateAuthorizationAmountKopecks(lines);

    /// <summary>
    /// Применяет результат складского резервирования: оставляет подтверждённые строки и переводит сагу
    /// к авторизации, отказу при пустом резерве либо к компенсации при ранней отмене.
    /// </summary>
    /// <param name="confirmedProductIds">Множество товаров, для которых резерв подтверждён.</param>
    /// <returns><c>true</c>, если переход применён; <c>false</c>, если текущее состояние не допускает операцию.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="confirmedProductIds"/> равен <c>null</c>.</exception>
    public bool ApplyReservationResult(IReadOnlySet<ProductId> confirmedProductIds)
    {
        ArgumentNullException.ThrowIfNull(confirmedProductIds);

        if (Step != SagaStep.AwaitingReservation)
        {
            return false;
        }

        if (Status != OrderStatus.Pending)
        {
            if (Status == OrderStatus.Cancelled && confirmedProductIds.Count > 0)
            {
                lines = lines.Where(line => confirmedProductIds.Contains(line.ProductId)).ToList();
                Step = SagaStep.Compensating;
            }
            else
            {
                Step = SagaStep.Compensated;
            }

            return true;
        }

        if (confirmedProductIds.Count == 0)
        {
            Status = OrderStatus.Failed;
            Step = SagaStep.ReservationFailed;
            FailureReason = OrderFailureReason.NoItemsAvailable.Name;
            return true;
        }

        lines = lines.Where(line => confirmedProductIds.Contains(line.ProductId)).ToList();
        Step = SagaStep.AwaitingAuthorization;
        return true;
    }

    /// <summary>
    /// Применяет подтверждённый исход авторизации платежа и запускает выделение товаров либо компенсацию.
    /// </summary>
    /// <param name="outcome">Исход авторизации PSP.</param>
    /// <param name="authorizationId">Идентификатор авторизации PSP (обязателен при <see cref="AuthorizationOutcome.Authorized"/>).</param>
    /// <returns><c>true</c>, если переход применён; <c>false</c>, если текущее состояние или идентификатор недопустимы.</returns>
    public bool ApplyAuthorizationResult(AuthorizationOutcome outcome, PaymentAuthorizationId authorizationId)
    {
        if (Step != SagaStep.AwaitingAuthorization)
        {
            return false;
        }

        if (outcome == AuthorizationOutcome.Authorized)
        {
            if (authorizationId.IsEmpty)
            {
                return false;
            }

            PaymentAuthorizationId = authorizationId;
            Step = SagaStep.AwaitingAllocation;
            return true;
        }

        Status = OrderStatus.Failed;
        FailureReason = OrderSagaTransitionPolicy.ResolveAuthorizationFailureReason(outcome).Name;
        Step = SagaStep.Compensating;
        return true;
    }

    /// <summary>
    /// Подтверждает выделение зарезервированных товаров на складе и переводит сагу к финальному списанию.
    /// </summary>
    /// <returns><c>true</c>, если переход применён; <c>false</c>, если этап не равен <see cref="SagaStep.AwaitingAllocation"/>.</returns>
    public bool ApplyAllocationResult()
    {
        if (Step != SagaStep.AwaitingAllocation)
        {
            return false;
        }

        Step = SagaStep.AwaitingCapture;
        return true;
    }

    /// <summary>
    /// Завершает заказ после подтверждённого списания ожидаемой авторизации и порождает Kafka-ready событие <see cref="OrderCompleted"/>.
    /// </summary>
    /// <param name="authorizationId">Идентификатор списанной авторизации PSP.</param>
    /// <param name="causationId">Непустой идентификатор сообщения списания, вызвавшего событие.</param>
    /// <param name="occurredAtUtc">Явное время завершения заказа в UTC (не <c>default</c>).</param>
    /// <returns><c>true</c>, если переход применён; <c>false</c>, если операция неприменима, повторна или параметры пусты.</returns>
    public bool ApplyCaptureResult(PaymentAuthorizationId authorizationId, Guid causationId,
        DateTimeOffset occurredAtUtc)
    {
        if (Step != SagaStep.AwaitingCapture
            || authorizationId.IsEmpty
            || PaymentAuthorizationId != authorizationId
            || causationId == Guid.Empty
            || occurredAtUtc == default)
        {
            return false;
        }

        Status = OrderStatus.Completed;
        Step = SagaStep.Captured;
        eventsBuffer ??= new List<OrderDomainEvent>(1);
        eventsBuffer.Add(new OrderCompleted(Id, causationId, occurredAtUtc, lines.ToArray()));
        return true;
    }

    /// <summary>
    /// Завершает этап компенсации саги, переводя заказ в <see cref="SagaStep.Compensated"/>.
    /// </summary>
    /// <returns><c>true</c>, если переход применён; <c>false</c>, если заказ не находится в компенсации.</returns>
    public bool CompleteCompensation()
    {
        if (Step != SagaStep.Compensating)
        {
            return false;
        }

        Step = SagaStep.Compensated;
        return true;
    }

    /// <summary>
    /// Отменяет заказ покупателем до начала списания и отмечает необходимость компенсации согласно политике саги.
    /// </summary>
    /// <returns><c>true</c>, если отмена применена; <c>false</c>, если заказ уже в списании либо завершён.</returns>
    public bool Cancel()
    {
        if (!OrderSagaTransitionPolicy.CanCancelOrExpire(Status, Step))
        {
            return false;
        }

        Status = OrderStatus.Cancelled;
        FailureReason = OrderFailureReason.CancelledByCustomer.Name;
        if (OrderSagaTransitionPolicy.RequiresImmediateCompensationOnCancel(Step))
        {
            Step = SagaStep.Compensating;
        }

        return true;
    }

    /// <summary>
    /// Завершает ожидающий заказ по истечении срока резерва; этап списания не затрагивается.
    /// </summary>
    /// <returns><c>true</c>, если переход применён; <c>false</c>, если заказ нельзя перевести в истёкший.</returns>
    public bool Expire()
    {
        if (!OrderSagaTransitionPolicy.CanCancelOrExpire(Status, Step))
        {
            return false;
        }

        Status = OrderStatus.Expired;
        FailureReason = OrderFailureReason.ReservationExpired.Name;
        Step = SagaStep.Compensated;
        return true;
    }

    /// <summary>
    /// Обрабатывает освобождение или истечение складского резерва с учётом текущего этапа саги.
    /// </summary>
    /// <param name="reason">Причина освобождения резерва.</param>
    /// <returns>Исход обработки для координации корзины и компенсации.</returns>
    public ReservationReleaseOutcome ApplyReservationRelease(ReleaseReason reason)
    {
        if (CompleteCompensation())
        {
            return ReservationReleaseOutcome.CompensationCompleted;
        }

        if (reason != ReleaseReason.Expired)
        {
            return ReservationReleaseOutcome.Ignored;
        }

        var inFlight = Step == SagaStep.AwaitingReservation;
        if (Status == OrderStatus.Cancelled && inFlight)
        {
            Step = SagaStep.Compensated;
            return ReservationReleaseOutcome.ExpiredLinesLocked;
        }

        if (!Expire())
        {
            return ReservationReleaseOutcome.Ignored;
        }

        return inFlight
            ? ReservationReleaseOutcome.ExpiredLinesLocked
            : ReservationReleaseOutcome.ExpiredLinesTaken;
    }

    /// <summary>
    /// Сохраняет позднюю авторизацию PSP для отменённого или истёкшего заказа строго один раз
    /// (чтобы инициировать компенсационный void без потери идентификатора).
    /// </summary>
    /// <param name="authorizationId">Непустой идентификатор поздней авторизации PSP.</param>
    /// <returns><c>true</c>, если идентификатор сохранён; <c>false</c>, если переход неприменим или уже записан.</returns>
    public bool RecordLateAuthorization(PaymentAuthorizationId authorizationId)
    {
        if (authorizationId.IsEmpty
            || !OrderSagaTransitionPolicy.CanRecordLateAuthorization(Status, PaymentAuthorizationId))
        {
            return false;
        }

        PaymentAuthorizationId = authorizationId;
        return true;
    }
}
