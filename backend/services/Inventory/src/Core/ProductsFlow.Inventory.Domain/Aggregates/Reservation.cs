using CSharpFunctionalExtensions;
using ProductsFlow.Inventory.Domain.DomainEvents;
using ProductsFlow.Inventory.Domain.Entities;
using ProductsFlow.Inventory.Domain.Enums;
using ProductsFlow.Inventory.Domain.Snapshots;
using ProductsFlow.Inventory.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Inventory.Domain.Aggregates;

/// <summary>
/// Агрегат резерва товаров заказа на базе <see cref="Entity{TId}"/> с подтверждёнными строками, сроком действия
/// и ленивым буфером доменных событий (0 аллокаций при <see cref="Reconstitute"/>).
/// </summary>
public sealed class Reservation : Entity<OrderId>
{
    private readonly List<ReservationLine> lines;
    private List<ReservationEvent>? eventsBuffer;

    private Reservation(OrderId orderId, ReservationState state)
        : base(orderId)
    {
        Status = state.Status;
        lines = state.Lines.ToList();
        ExpiresAt = state.ExpiresAt;
        CreatedAt = state.CreatedAt;
    }

    /// <summary>
    /// Идентификатор заказа (совместимый <see cref="Guid"/>-аксессор к <see cref="Entity{TId}.Id"/>).
    /// </summary>
    public Guid OrderId => Id.Value;

    /// <summary>
    /// Текущее состояние жизненного цикла резерва.
    /// </summary>
    public ReservationStatus Status { get; private set; }

    /// <summary>
    /// Строки агрегата, доступные только для чтения.
    /// </summary>
    public IReadOnlyList<ReservationLine> Lines => lines.AsReadOnly();

    /// <summary>
    /// Момент истечения резерва в UTC.
    /// </summary>
    public DateTimeOffset ExpiresAt { get; }

    /// <summary>
    /// Время создания записи в UTC.
    /// </summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>
    /// Накопленные доменные события; чтение не очищает буфер и не аллоцирует список при отсутствии событий.
    /// </summary>
    public IReadOnlyList<ReservationEvent> Events =>
        eventsBuffer is null ? Array.Empty<ReservationEvent>() : eventsBuffer.AsReadOnly();

    /// <summary>
    /// Возвращает накопленные события и очищает их внутренний буфер.
    /// </summary>
    /// <returns>Снимок накопленных событий; пустая коллекция при отсутствии событий.</returns>
    public IReadOnlyList<ReservationEvent> PullEvents()
    {
        if (eventsBuffer is null || eventsBuffer.Count == 0)
        {
            return Array.Empty<ReservationEvent>();
        }

        var snapshot = eventsBuffer.ToArray();
        eventsBuffer.Clear();
        return snapshot;
    }

    /// <summary>
    /// Проверяет, истёк ли срок действия активного резерва на момент <paramref name="nowUtc"/>.
    /// </summary>
    /// <param name="nowUtc">Проверяемый момент времени в UTC.</param>
    /// <returns><c>true</c>, если резерв активен и срок действия истёк.</returns>
    public bool IsExpiredAt(DateTimeOffset nowUtc) =>
        Status == ReservationStatus.Active && ExpiresAt <= nowUtc;

    /// <summary>
    /// Проверяет, допустимо ли выделение резерва на момент <paramref name="nowUtc"/>.
    /// </summary>
    /// <param name="nowUtc">Проверяемый момент времени в UTC.</param>
    /// <returns><c>true</c>, если резерв активен и срок действия ещё не истёк.</returns>
    public bool CanAllocateAt(DateTimeOffset nowUtc) =>
        Status == ReservationStatus.Active && ExpiresAt > nowUtc;

    /// <summary>
    /// Создаёт активный резерв по типизированным <see cref="ValueObjects.OrderId"/> и <see cref="ReservationTtl"/>.
    /// </summary>
    /// <param name="orderId">Типизированный идентификатор заказа.</param>
    /// <param name="lines">Снимок товарных строк резерва.</param>
    /// <param name="ttl">Валидированный срок действия резерва.</param>
    /// <param name="occurredAtUtc">Явное время создания резерва в UTC.</param>
    /// <returns>Активный резерв со сроком действия и событием <c>inventory.reserved.v1</c>.</returns>
    /// <exception cref="ArgumentException"><paramref name="orderId"/> или <paramref name="ttl"/> не инициализирован.</exception>
    public static Reservation Create(
        OrderId orderId,
        IEnumerable<ReservationLine> lines,
        ReservationTtl ttl,
        DateTimeOffset occurredAtUtc)
    {
        if (orderId == default)
        {
            throw new ArgumentException(ReservationErrors.InvalidOrderId().Description, nameof(orderId));
        }

        if (ttl == default)
        {
            throw new ArgumentException(ReservationErrors.InvalidReservationTtl().Description, nameof(ttl));
        }

        ArgumentNullException.ThrowIfNull(lines);

        var state = new ReservationState(
            orderId.Value,
            ReservationStatus.Active,
            lines.ToArray(),
            occurredAtUtc.Add(ttl.ToTimeSpan()),
            occurredAtUtc);

        var reservation = new Reservation(orderId, state);
        reservation.Emit(InventoryEventType.ReservationCreated, occurredAtUtc);
        return reservation;
    }

    /// <summary>
    /// Создаёт активный резерв до указанного срока и событие с подтверждёнными и недоступными строками.
    /// </summary>
    /// <param name="orderId">Непустой идентификатор заказа.</param>
    /// <param name="lines">Снимок товарных строк для операции.</param>
    /// <param name="ttlMinutes">Срок действия резерва в минутах (1..1440).</param>
    /// <param name="occurredAtUtc">Текущее время в UTC для расчёта срока действия.</param>
    /// <returns>Активный резерв со сроком действия и накопленным событием резервирования.</returns>
    /// <exception cref="ArgumentException"><paramref name="orderId"/> пуст либо <paramref name="ttlMinutes"/> вне диапазона.</exception>
    public static Reservation Create(
        Guid orderId,
        IEnumerable<ReservationLine> lines,
        int ttlMinutes,
        DateTimeOffset occurredAtUtc)
    {
        var idResult = ValueObjects.OrderId.Create(orderId);
        if (idResult.IsFailure)
        {
            throw new ArgumentException(idResult.Error.Description, nameof(orderId));
        }

        var ttlResult = ReservationTtl.Create(ttlMinutes);
        if (ttlResult.IsFailure)
        {
            throw new ArgumentException(ttlResult.Error.Description, nameof(ttlMinutes));
        }

        return Create(idResult.Value, lines, ttlResult.Value, occurredAtUtc);
    }

    /// <summary>
    /// Восстанавливает агрегат из доверенного снимка без повторного создания событий и без аллокации буфера.
    /// </summary>
    /// <param name="state">Доверенный снимок сохранённого состояния агрегата.</param>
    /// <returns>Восстановленный агрегат.</returns>
    public static Reservation Reconstitute(ReservationState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var idResult = ValueObjects.OrderId.Create(state.OrderId);
        if (idResult.IsFailure)
        {
            throw new ArgumentException(idResult.Error.Description, nameof(state));
        }

        return new Reservation(idResult.Value, state);
    }

    /// <summary>
    /// Возвращает снимок состояния, необходимый для восстановления агрегата.
    /// </summary>
    /// <returns>Снимок текущих полей; его создание не очищает события.</returns>
    public ReservationState Snapshot() => new(OrderId, Status, lines.ToArray(), ExpiresAt, CreatedAt);

    /// <summary>
    /// Переводит активный непросроченный резерв в выделенный и создаёт событие <c>inventory.allocated.v1</c>.
    /// </summary>
    /// <param name="occurredAtUtc">Явное время операции в UTC.</param>
    /// <returns>Успех либо доменная ошибка (<c>reservation_not_active</c> или <c>reservation_expired</c>).</returns>
    public UnitResult<DomainError> Allocate(DateTimeOffset occurredAtUtc)
    {
        if (Status != ReservationStatus.Active)
        {
            return UnitResult.Failure(ReservationErrors.ReservationNotActive());
        }

        if (IsExpiredAt(occurredAtUtc))
        {
            return UnitResult.Failure(ReservationErrors.ReservationExpired());
        }

        Status = ReservationStatus.Allocated;
        Emit(InventoryEventType.ReservationAllocated, occurredAtUtc);
        return UnitResult.Success<DomainError>();
    }

    /// <summary>
    /// Освобождает активный или выделенный резерв и создаёт событие <c>inventory.released.v1</c> с причиной освобождения.
    /// </summary>
    /// <param name="reason">Причина освобождения резерва.</param>
    /// <param name="occurredAtUtc">Явное время операции в UTC.</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата не изменяется.</returns>
    public UnitResult<DomainError> Release(ReservationReleaseReason reason, DateTimeOffset occurredAtUtc)
    {
        if (Status is not (ReservationStatus.Active or ReservationStatus.Allocated))
        {
            return UnitResult.Failure(ReservationErrors.ReservationNotActive());
        }

        Status = reason == ReservationReleaseReason.Manual ? ReservationStatus.Released : ReservationStatus.Expired;
        Emit(InventoryEventType.ReservationReleased, occurredAtUtc, reason);
        return UnitResult.Success<DomainError>();
    }

    private void Emit(InventoryEventType eventKind, DateTimeOffset occurredAtUtc, ReservationReleaseReason? reason = null)
    {
        eventsBuffer ??= [];
        var isCreated = eventKind == InventoryEventType.ReservationCreated;
        eventsBuffer.Add(new ReservationEvent(
            eventKind,
            OrderId,
            occurredAtUtc,
            isCreated ? ExpiresAt : null,
            lines.Where(line => line.Status == ReservationLineStatus.Confirmed).ToArray(),
            isCreated ? lines.Where(line => line.Status == ReservationLineStatus.Unavailable).ToArray() : [],
            reason));
    }
}
