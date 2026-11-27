namespace ProductsFlow.Support.Domain.Enums;

/// <summary>
/// Smart Enum версионированных доменных событий микросервиса Support и их ключей маршрутизации RabbitMQ.
/// </summary>
public sealed class SupportEventType
{
    /// <summary>
    /// Создание нового обращения (<c>ticket.created.v1</c>).
    /// </summary>
    public static readonly SupportEventType TicketCreated = new("ticket.created.v1");

    /// <summary>
    /// Добавление сообщения в обращение (<c>ticket.message_added.v1</c>).
    /// </summary>
    public static readonly SupportEventType MessageAdded = new("ticket.message_added.v1");

    /// <summary>
    /// Редактирование сообщения обращения (<c>ticket.message_edited.v1</c>).
    /// </summary>
    public static readonly SupportEventType MessageEdited = new("ticket.message_edited.v1");

    /// <summary>
    /// Мягкое удаление сообщения обращения (<c>ticket.message_deleted.v1</c>).
    /// </summary>
    public static readonly SupportEventType MessageDeleted = new("ticket.message_deleted.v1");

    /// <summary>
    /// Изменение статуса обращения (<c>ticket.status_changed.v1</c>).
    /// </summary>
    public static readonly SupportEventType StatusChanged = new("ticket.status_changed.v1");

    /// <summary>
    /// Все поддерживаемые виды доменных событий Support.
    /// </summary>
    public static IReadOnlyList<SupportEventType> All { get; } =
    [
        TicketCreated,
        MessageAdded,
        MessageEdited,
        MessageDeleted,
        StatusChanged
    ];

    private SupportEventType(string name)
    {
        Name = name;
    }

    /// <summary>
    /// Версионированное имя события и routing key в exchange <c>productsflow.events</c>.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Имя агрегата для межсервисной маршрутизации.
    /// </summary>
    public string AggregateType => "Ticket";

    /// <summary>
    /// Ищет <see cref="SupportEventType"/> по версионированному имени события.
    /// </summary>
    /// <param name="name">Имя события.</param>
    /// <returns>Найденный вид события либо <c>null</c>.</returns>
    public static SupportEventType? FromName(string? name) =>
        string.IsNullOrWhiteSpace(name)
            ? null
            : All.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.Ordinal));

    /// <inheritdoc />
    public override string ToString() => Name;
}
