using CSharpFunctionalExtensions;
using ProductsFlow.Inventory.Domain.DomainEvents;
using ProductsFlow.Inventory.Domain.Entities;
using ProductsFlow.Inventory.Domain.Snapshots;
using ProductsFlow.Inventory.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Inventory.Domain.Aggregates;

/// <summary>
/// Резерв товаров заказа с подтверждёнными строками и сроком действия.
/// </summary>
public sealed class Reservation
{
    private readonly List<ReservationLine> lines;
    private readonly List<ReservationEvent> events = [];

    private Reservation(ReservationState state)
    {
        OrderId = state.OrderId;
        Status = state.Status;
        this.lines = state.Lines.ToList();
        ExpiresAt = state.ExpiresAt;
        CreatedAt = state.CreatedAt;
    }

    /// <summary>
    /// Идентификатор заказа.
    /// </summary>
    public Guid OrderId
    {
        get;
    }

    /// <summary>
    /// Текущее состояние жизненного цикла.
    /// </summary>
    public ReservationStatus Status
    {
        get;
        private set;
    }

    /// <summary>
    /// Строки агрегата, доступные только для чтения.
    /// </summary>
    public IReadOnlyList<ReservationLine> Lines => this.lines.AsReadOnly();

    /// <summary>
    /// Момент истечения резерва.
    /// </summary>
    public DateTimeOffset ExpiresAt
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
    /// Накопленные доменные события; чтение не очищает буфер.
    /// </summary>
    public IReadOnlyList<ReservationEvent> Events => this.events.AsReadOnly();

    /// <summary>
    /// Возвращает накопленные события и очищает их внутренний буфер.
    /// </summary>
    /// <returns>Снимок накопленных событий; пустая коллекция при отсутствии событий. Буфер агрегата очищается.</returns>
    public IReadOnlyList<ReservationEvent> PullEvents()
    {
        var events = this.events.ToArray();
        this.events.Clear();
        return events;
    }

    /// <summary>
    /// Создаёт активный резерв до указанного срока и событие с подтверждёнными и недоступными строками.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="lines">Снимок товарных строк для операции.</param>
    /// <param name="ttlMinutes">Срок действия резерва в минутах относительно переданного времени.</param>
    /// <param name="now">Текущее время для расчёта срока действия или готовности отправки.</param>
    /// <returns>Активный резерв со сроком действия и накопленным событием резервирования.</returns>
    public static Reservation Create(Guid orderId, IEnumerable<ReservationLine> lines, int ttlMinutes,
        DateTimeOffset now)
    {
        var reservation = new Reservation(new(orderId, ReservationStatus.Active, lines.ToArray(),
            now.AddMinutes(ttlMinutes), now));
        reservation.Emit("inventory.reserved.v1");
        return reservation;
    }

    /// <summary>
    /// Восстанавливает агрегат из доверенного снимка без повторного создания событий.
    /// </summary>
    /// <param name="state">Доверенный снимок сохранённого состояния агрегата.</param>
    /// <returns>Восстановленный агрегат без накопленных событий прежних операций.</returns>
    public static Reservation Reconstitute(ReservationState state) => new(state);

    /// <summary>
    /// Возвращает снимок состояния, необходимый для восстановления агрегата.
    /// </summary>
    /// <returns>Снимок текущих полей; его создание не очищает события.</returns>
    public ReservationState Snapshot() => new(OrderId, Status, this.lines.ToArray(), ExpiresAt, CreatedAt);

    private void Emit(string type, ReservationReleaseReason? reason = null) => this.events.Add(new(type, OrderId,
        type == "inventory.reserved.v1" ? ExpiresAt : null,
        this.lines.Where(line => line.Status == ReservationLineStatus.Confirmed).ToArray(),
        type == "inventory.reserved.v1"
            ? this.lines.Where(line => line.Status == ReservationLineStatus.Unavailable).ToArray()
            : [], reason));

    /// <summary>
    /// Переводит активный резерв в выделенный и создаёт событие выделения.
    /// </summary>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата не изменяется.</returns>
    public UnitResult<DomainError> Allocate()
    {
        if (Status != ReservationStatus.Active)
        {
            return UnitResult.Failure(ReservationErrors.ReservationNotActive());
        }

        Status = ReservationStatus.Allocated;
        Emit("inventory.allocated.v1");
        return UnitResult.Success<DomainError>();
    }

    /// <summary>
    /// Освобождает активный или выделенный резерв и создаёт событие с причиной освобождения.
    /// </summary>
    /// <param name="reason">Причина освобождения резерва или возврата товаров.</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата не изменяется.</returns>
    public UnitResult<DomainError> Release(ReservationReleaseReason reason)
    {
        if (Status is not (ReservationStatus.Active or ReservationStatus.Allocated))
        {
            return UnitResult.Failure(ReservationErrors.ReservationNotActive());
        }

        Status = reason == ReservationReleaseReason.Manual ? ReservationStatus.Released : ReservationStatus.Expired;
        Emit("inventory.released.v1", reason);
        return UnitResult.Success<DomainError>();
    }
}
