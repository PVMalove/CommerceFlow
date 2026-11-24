using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Order.Domain.DomainEvents;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Snapshots;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.Aggregates;

// Pure aggregate: the caller persists changes and events in one transaction.
/// <summary>
/// Корень агрегата заказа; хранит оплачиваемые строки и допустимые переходы оформления.
/// </summary>
public sealed class Order
{
    private List<OrderLine> lines;
    private readonly List<OrderCompleted> events = [];

    /// <summary>
    /// Идентификатор заказа.
    /// </summary>
    public Guid Id
    {
        get;
    }

    /// <summary>
    /// Идентификатор пользователя.
    /// </summary>
    public Guid UserId
    {
        get;
    }

    /// <summary>
    /// Время создания записи с часовым поясом.
    /// </summary>
    public DateTimeOffset CreatedAt
    {
        get;
    }

    /// <summary>
    /// Текущее состояние жизненного цикла.
    /// </summary>
    public OrderStatus Status
    {
        get;
        private set;
    } = OrderStatus.Pending;

    /// <summary>
    /// Текущий этап саги оформления.
    /// </summary>
    public SagaStep Step
    {
        get;
        private set;
    } = SagaStep.AwaitingReservation;

    /// <summary>
    /// Причина неуспешного завершения; <c>null</c>, если причина не установлена.
    /// </summary>
    public string? FailureReason
    {
        get;
        private set;
    }

    /// <summary>
    /// Идентификатор известной авторизации платежа либо <c>null</c>.
    /// </summary>
    public Guid? PaymentAuthorizationId
    {
        get;
        private set;
    }

    /// <summary>
    /// Строки агрегата, доступные только для чтения.
    /// </summary>
    public IReadOnlyList<OrderLine> Lines => this.lines.AsReadOnly();

    /// <summary>
    /// Накопленные доменные события; чтение не очищает буфер.
    /// </summary>
    public IReadOnlyList<OrderCompleted> Events => this.events.AsReadOnly();

    /// <summary>
    /// Возвращает накопленные события и очищает их внутренний буфер.
    /// </summary>
    /// <returns>Снимок накопленных событий; пустая коллекция при отсутствии событий. Буфер агрегата очищается.</returns>
    public IReadOnlyList<OrderCompleted> PullEvents()
    {
        var events = this.events.ToArray();
        this.events.Clear();
        return events;
    }

    /// <summary>
    /// Инициализирует заказ со снимком строк и начальным этапом резервирования.
    /// </summary>
    /// <param name="id">Идентификатор записи.</param>
    /// <param name="userId">Идентификатор пользователя.</param>
    /// <param name="lines">Снимок товарных строк для операции.</param>
    /// <param name="createdAt">Время создания; <c>null</c> выбирает текущее время UTC.</param>
    private Order(Guid id, Guid userId, IEnumerable<OrderLine> lines, DateTimeOffset? createdAt = null)
    {
        Id = id;
        UserId = userId;
        CreatedAt = createdAt ?? DateTimeOffset.UtcNow;
        this.lines = lines.ToList();
    }

    // Previously emitted events must not be emitted again when loading an aggregate.
    /// <summary>
    /// Создаёт заказ с непустым снимком уникальных товарных строк.
    /// </summary>
    /// <param name="id">Непустой идентификатор заказа.</param>
    /// <param name="userId">Непустой идентификатор покупателя.</param>
    /// <param name="lines">Непустой набор строк; <c>null</c> возвращает ошибку валидации.</param>
    /// <param name="createdAt">Время создания; <c>null</c> выбирает текущее время UTC.</param>
    /// <returns>Заказ на этапе резервирования либо ошибка идентификаторов или строк.</returns>
    public static Result<Order, DomainError> Create(Guid id, Guid userId, IEnumerable<OrderLine>? lines,
        DateTimeOffset? createdAt = null)
    {
        var snapshot = lines?.ToArray();
        if (id == Guid.Empty || userId == Guid.Empty || snapshot is null || snapshot.Length == 0
            || snapshot.Any(line => line is null) ||
            snapshot.Select(line => line.Id).Distinct().Count() != snapshot.Length
            || snapshot.Select(line => line.ProductId).Distinct().Count() != snapshot.Length)
        {
            return Result.Failure<Order, DomainError>(OrderErrors.InvalidOrder());
        }

        return new Order(id, userId, snapshot, createdAt);
    }

    /// <summary>
    /// Восстанавливает агрегат из доверенного снимка без повторного создания событий.
    /// </summary>
    /// <param name="state">Доверенный снимок сохранённого состояния агрегата.</param>
    /// <returns>Восстановленный агрегат без накопленных событий прежних операций.</returns>
    public static Order Reconstitute(OrderState state) => new(state.Id, state.UserId, state.Lines, state.CreatedAt)
    {
        Status = state.Status,
        Step = state.Step,
        FailureReason = state.FailureReason,
        PaymentAuthorizationId = state.PaymentAuthorizationId
    };

    /// <summary>
    /// Возвращает снимок состояния, необходимый для восстановления агрегата.
    /// </summary>
    /// <returns>Снимок текущих полей; его создание не очищает события.</returns>
    public OrderState Snapshot() => new(Id, UserId, Status, Step, this.lines.ToArray(), FailureReason, CreatedAt,
        PaymentAuthorizationId);

    /// <summary>
    /// Вычисляет сумму строк заказа в копейках с проверкой переполнения.
    /// </summary>
    /// <returns>Сумма количества, умноженного на цену, в копейках; <c>0</c> для пустого заказа.</returns>
    /// <exception cref="OverflowException">Стоимость строки или сумма заказа не помещается в <see cref="long"/>.</exception>
    public long AuthorizationAmountKopecks() => this.lines.Aggregate(0L,
        (sum, line) => checked(sum + checked(line.Quantity * line.UnitPriceKopecks)));

    /// <summary>
    /// Оставляет подтверждённые товары и переводит сагу к авторизации, ошибке либо компенсации.
    /// </summary>
    /// <param name="confirmedProductIds">Множество товаров, для которых резерв подтверждён.</param>
    /// <returns><c>true</c>, если переход применён; <c>false</c>, если текущее состояние не допускает операцию.</returns>
    public bool ApplyReservationResult(IReadOnlySet<Guid> confirmedProductIds)
    {
        if (Step != SagaStep.AwaitingReservation)
        {
            return false;
        }

        if (Status != OrderStatus.Pending)
        {
            if (Status == OrderStatus.Cancelled && confirmedProductIds.Count > 0)
            {
                this.lines = this.lines.Where(line => confirmedProductIds.Contains(line.ProductId)).ToList();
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
            FailureReason = "NO_ITEMS_AVAILABLE";
            return true;
        }

        this.lines = this.lines.Where(line => confirmedProductIds.Contains(line.ProductId)).ToList();
        Step = SagaStep.AwaitingAuthorization;
        return true;
    }

    /// <summary>
    /// Принимает авторизацию и запускает выделение товаров либо компенсацию при отказе.
    /// </summary>
    /// <param name="outcome">Подтверждённый результат операции PSP.</param>
    /// <param name="authorizationId">Идентификатор авторизации PSP.</param>
    /// <returns><c>true</c>, если переход применён; <c>false</c>, если текущее состояние не допускает операцию.</returns>
    public bool ApplyAuthorizationResult(AuthorizationOutcome outcome, Guid authorizationId)
    {
        if (Step != SagaStep.AwaitingAuthorization)
        {
            return false;
        }

        if (outcome == AuthorizationOutcome.Authorized)
        {
            PaymentAuthorizationId = authorizationId;
            Step = SagaStep.AwaitingAllocation;
        }
        else
        {
            Status = OrderStatus.Failed;
            FailureReason = outcome == AuthorizationOutcome.Declined ? "PAYMENT_DECLINED" : "PAYMENT_TIMED_OUT";
            Step = SagaStep.Compensating;
        }

        return true;
    }

    /// <summary>
    /// Принимает выделение товаров только на этапе ожидания выделения.
    /// </summary>
    /// <returns><c>true</c>, если переход применён; <c>false</c>, если текущее состояние не допускает операцию.</returns>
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
    /// Завершает заказ для ожидаемой авторизации и создаёт событие завершения.
    /// </summary>
    /// <param name="authorizationId">Идентификатор авторизации PSP.</param>
    /// <param name="causationId">Идентификатор сообщения, вызвавшего событие.</param>
    /// <returns><c>true</c>, если переход применён; <c>false</c>, если текущее состояние не допускает операцию.</returns>
    public bool ApplyCaptureResult(Guid authorizationId, Guid causationId)
    {
        if (Step != SagaStep.AwaitingCapture || PaymentAuthorizationId != authorizationId)
        {
            return false;
        }

        Status = OrderStatus.Completed;
        Step = SagaStep.Captured;
        this.events.Add(new OrderCompleted(Id, causationId) { Lines = this.lines.ToArray() });
        return true;
    }

    /// <summary>
    /// Завершает компенсацию, если заказ находится на соответствующем этапе.
    /// </summary>
    /// <returns><c>true</c>, если переход применён; <c>false</c>, если текущее состояние не допускает операцию.</returns>
    public bool CompleteCompensation()
    {
        if (Step != SagaStep.Compensating)
        {
            return false;
        }

        Step = SagaStep.Compensated;
        return true;
    }

    private bool IsPendingBeforeCapture() => Status == OrderStatus.Pending &&
                                             Step is SagaStep.AwaitingReservation or SagaStep.AwaitingAuthorization
                                                 or SagaStep.AwaitingAllocation;

    /// <summary>
    /// Отменяет ожидающий заказ до списания и отмечает необходимость компенсации.
    /// </summary>
    /// <returns><c>true</c>, если переход применён; <c>false</c>, если текущее состояние не допускает операцию.</returns>
    public bool Cancel()
    {
        if (!IsPendingBeforeCapture())
        {
            return false;
        }

        Status = OrderStatus.Cancelled;
        FailureReason = "CANCELLED_BY_CUSTOMER";
        if (Step != SagaStep.AwaitingReservation)
        {
            Step = SagaStep.Compensating;
        }

        return true;
    }

    /// <summary>
    /// Завершает ожидающий заказ по истечении резерва; этап списания не затрагивается.
    /// </summary>
    /// <returns><c>true</c>, если переход применён; <c>false</c>, если текущее состояние не допускает операцию.</returns>
    public bool Expire()
    {
        if (!IsPendingBeforeCapture())
        {
            return false;
        }

        Status = OrderStatus.Expired;
        FailureReason = "RESERVATION_EXPIRED";
        Step = SagaStep.Compensated;
        return true;
    }

    /// <summary>
    /// Обрабатывает освобождение или истечение резерва с учётом этапа оформления.
    /// </summary>
    /// <param name="reason">Причина освобождения резерва или возврата товаров.</param>
    /// <returns>Результат компенсации или истечения резерва; игнорирование, если переход неприменим.</returns>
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

        return inFlight ? ReservationReleaseOutcome.ExpiredLinesLocked : ReservationReleaseOutcome.ExpiredLinesTaken;
    }

    /// <summary>
    /// Сохраняет позднюю авторизацию отменённого или истёкшего заказа только один раз.
    /// </summary>
    /// <param name="authorizationId">Идентификатор авторизации PSP.</param>
    /// <returns><c>true</c>, если переход применён; <c>false</c>, если текущее состояние не допускает операцию.</returns>
    public bool RecordLateAuthorization(Guid authorizationId)
    {
        if (Status is not (OrderStatus.Cancelled or OrderStatus.Expired) || PaymentAuthorizationId is not null)
        {
            return false;
        }

        PaymentAuthorizationId = authorizationId;
        return true;
    }
}
