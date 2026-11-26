using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Support.Domain.DomainEvents;
using ProductsFlow.Support.Domain.Entities;
using ProductsFlow.Support.Domain.Errors;
using ProductsFlow.Support.Domain.Snapshots;
using ProductsFlow.Support.Domain.ValueObjects;

namespace ProductsFlow.Support.Domain.Aggregates;

/// <summary>
/// Корень агрегата обращения; контролирует сообщения, статусы и обезличивание.
/// </summary>
public sealed class Ticket
{
    /// <summary>
    /// Текст системного сообщения, закрывающего обращение удалённого пользователя.
    /// </summary>
    public const string UserDeletedMessage = "[Пользователь удалён]";

    private readonly List<TicketMessage> messages;
    private readonly List<TicketEvent> events = [];

    private Ticket(TicketState state)
    {
        Id = state.Id;
        AuthorId = state.AuthorId;
        Subject = state.Subject;
        Status = state.Status;
        CreatedAt = state.CreatedAt;
        this.messages = state.Messages.Select(s => new TicketMessage(s)).ToList();
        if (this.messages.Count == 0 || this.messages[0].TicketId != Id ||
            (AuthorId is not null && this.messages[0].AuthorId != AuthorId))
        {
            throw new ArgumentException("First message must belong to ticket and author.");
        }
    }

    /// <summary>
    /// Идентификатор обращения.
    /// </summary>
    public Guid Id
    {
        get;
    }

    /// <summary>
    /// Идентификатор автора; <c>null</c> означает обезличенную или системную запись.
    /// </summary>
    public Guid? AuthorId
    {
        get;
        private set;
    }

    /// <summary>
    /// Тема обращения.
    /// </summary>
    public string Subject
    {
        get;
    }

    /// <summary>
    /// Текущее состояние жизненного цикла.
    /// </summary>
    public TicketStatus Status
    {
        get;
        private set;
    }

    /// <summary>
    /// Время создания записи с часовым поясом.
    /// </summary>
    public DateTimeOffset CreatedAt
    {
        get;
    }

    /// <summary>
    /// Сообщения обращения в порядке хранения.
    /// </summary>
    public IReadOnlyList<TicketMessage> Messages => this.messages.AsReadOnly();

    /// <summary>
    /// Накопленные доменные события; чтение не очищает буфер.
    /// </summary>
    public IReadOnlyList<TicketEvent> Events => this.events.AsReadOnly();

    /// <summary>
    /// Возвращает накопленные события и очищает их внутренний буфер.
    /// </summary>
    /// <returns>Снимок накопленных событий; пустая коллекция при отсутствии событий. Буфер агрегата очищается.</returns>
    public IReadOnlyList<TicketEvent> PullEvents()
    {
        var events = this.events.ToArray();
        this.events.Clear();
        return events;
    }

    /// <summary>
    /// Создаёт обращение с первым сообщением после проверки темы и текста.
    /// </summary>
    /// <param name="authorId">Идентификатор автора обращения или сообщения.</param>
    /// <param name="subject">Тема обращения; после удаления внешних пробелов содержит от 1 до 200 символов.</param>
    /// <param name="firstMessage">Первое сообщение; после удаления внешних пробелов содержит от 1 до 10000 символов.</param>
    /// <returns>Успешное значение либо доменная ошибка.</returns>
    public static Result<Ticket, DomainError> Create(Guid authorId, string subject, string firstMessage)
    {
        var validSubject = TicketMessage.Validate(subject, 200, SupportErrors.InvalidSubject());
        var validMessage = TicketMessage.Validate(firstMessage, 10000, SupportErrors.InvalidFirstMessage());
        var errors = new List<DomainError>();
        if (validSubject.IsFailure)
        {
            errors.Add(validSubject.Error);
        }

        if (validMessage.IsFailure)
        {
            errors.Add(validMessage.Error);
        }

        if (errors.Count > 0)
        {
            return Result.Failure<Ticket, DomainError>(DomainErrorList.Of(errors));
        }

        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var ticket = new Ticket(new(id, authorId, validSubject.Value, TicketStatus.Open,
            [new(Guid.NewGuid(), id, authorId, validMessage.Value, now, false, false)], now));
        ticket.events.Add(new("ticket.created.v1", id, AuthorId: authorId));
        return Result.Success<Ticket, DomainError>(ticket);
    }

    /// <summary>
    /// Восстанавливает агрегат из доверенного снимка без повторного создания событий.
    /// </summary>
    /// <param name="state">Доверенный снимок сохранённого состояния агрегата.</param>
    /// <returns>Восстановленный агрегат без накопленных событий прежних операций.</returns>
    /// <exception cref="ArgumentException">Отсутствует первое сообщение либо оно не принадлежит обращению и его автору.</exception>
    public static Ticket Reconstitute(TicketState state) => new(state);

    /// <summary>
    /// Возвращает снимок состояния, необходимый для восстановления агрегата.
    /// </summary>
    /// <returns>Снимок текущих полей; его создание не очищает события.</returns>
    public TicketState Snapshot() => new(Id, AuthorId, Subject, Status,
        this.messages.Select(m => m.Snapshot()).ToArray(), CreatedAt);

    /// <summary>
    /// Добавляет сообщение и событие; ответ автора повторно открывает решённое обращение.
    /// </summary>
    /// <param name="authorId">Идентификатор автора обращения или сообщения.</param>
    /// <param name="body">Тело сообщения или текст, проверяемый операцией.</param>
    /// <param name="actorCategory">Категория участника: пользователь, администратор или система.</param>
    /// <param name="isSystem">Признак системного сообщения, недоступного для обычного редактирования.</param>
    /// <returns>Успешное значение либо доменная ошибка.</returns>
    public Result<TicketMessage, DomainError> AddMessage(Guid authorId, string body, string actorCategory,
        bool isSystem = false)
    {
        if (Status == TicketStatus.Closed)
        {
            return Result.Failure<TicketMessage, DomainError>(SupportErrors.TicketClosed());
        }

        var valid = TicketMessage.Validate(body, 10000, SupportErrors.InvalidBody());
        if (valid.IsFailure)
        {
            return Result.Failure<TicketMessage, DomainError>(valid.Error);
        }

        var message = new TicketMessage(new(Guid.NewGuid(), Id, authorId, valid.Value, DateTimeOffset.UtcNow, isSystem,
            false));
        this.messages.Add(message);
        this.events.Add(new("ticket.message_added.v1", Id, message.Id, ActorCategory: actorCategory));
        if (actorCategory == "user" && authorId == AuthorId && Status == TicketStatus.Resolved)
        {
            SetStatus(TicketStatus.InProgress, actorCategory);
        }

        return Result.Success<TicketMessage, DomainError>(message);
    }

    /// <summary>
    /// Переводит обращение на следующий разрешённый этап и создаёт событие.
    /// </summary>
    /// <param name="status">Целевое состояние жизненного цикла.</param>
    /// <param name="actorCategory">Категория участника: пользователь, администратор или система.</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата не изменяется.</returns>
    /// <exception cref="InvalidOperationException">Восстановленное обращение содержит неподдерживаемый исходный статус.</exception>
    public UnitResult<DomainError> ChangeStatus(TicketStatus status, string actorCategory)
    {
        if (Status == TicketStatus.Closed)
        {
            return UnitResult.Failure(SupportErrors.TicketClosed());
        }

        var expected = Status switch
        {
            TicketStatus.Open => TicketStatus.InProgress,
            TicketStatus.InProgress => TicketStatus.Resolved,
            TicketStatus.Resolved => TicketStatus.Closed,
            _ => throw new InvalidOperationException("Unknown ticket status")
        };
        if (status != expected)
        {
            return UnitResult.Failure(SupportErrors.InvalidStatus());
        }

        SetStatus(status, actorCategory);
        return UnitResult.Success<DomainError>();
    }

    /// <summary>
    /// Убирает ссылки на удалённого пользователя и закрывает его незакрытое обращение с системным сообщением.
    /// </summary>
    /// <param name="userId">Идентификатор пользователя.</param>
    /// <returns><c>true</c>, если удалённый пользователь был автором обращения; иначе <c>false</c>, даже если обезличены отдельные сообщения.</returns>
    public bool AnonymizeDeletedUser(Guid userId)
    {
        var owns = AuthorId == userId;
        if (owns)
        {
            AuthorId = null;
        }

        foreach (var message in this.messages.Where(m => m.AuthorId == userId))
        {
            message.AuthorId = null;
        }

        if (!owns || Status == TicketStatus.Closed)
        {
            return owns;
        }

        SetStatus(TicketStatus.Closed, "system");
        var systemMessage = new TicketMessage(new(Guid.NewGuid(), Id, null, UserDeletedMessage, DateTimeOffset.UtcNow,
            true, false));
        this.messages.Add(systemMessage);
        this.events.Add(new("ticket.message_added.v1", Id, systemMessage.Id, ActorCategory: "system"));
        return true;
    }

    /// <summary>
    /// Изменяет сообщение автора и создаёт событие; закрытое обращение запрещает редактирование.
    /// </summary>
    /// <param name="messageId">Идентификатор сообщения для изменения или дедупликации.</param>
    /// <param name="authorId">Идентификатор автора обращения или сообщения.</param>
    /// <param name="body">Тело сообщения или текст, проверяемый операцией.</param>
    /// <param name="actorCategory">Категория участника: пользователь, администратор или система.</param>
    /// <returns>Успешное значение либо доменная ошибка.</returns>
    public Result<TicketMessage, DomainError> EditMessage(Guid messageId, Guid authorId, string body,
        string actorCategory)
    {
        if (Status == TicketStatus.Closed)
        {
            return Result.Failure<TicketMessage, DomainError>(SupportErrors.TicketClosed());
        }

        var message = this.messages.Find(m => m.Id == messageId);
        if (message is null || message.AuthorId != authorId)
        {
            return Result.Failure<TicketMessage, DomainError>(SupportErrors.NotFound());
        }

        var result = message.Edit(body);
        if (result.IsFailure)
        {
            return Result.Failure<TicketMessage, DomainError>(result.Error);
        }

        this.events.Add(new("ticket.message_edited.v1", Id, message.Id, ActorCategory: actorCategory));
        return Result.Success<TicketMessage, DomainError>(message);
    }

    /// <summary>
    /// Помечает сообщение удалённым с проверкой прав; администратор может удалять сообщения закрытого обращения.
    /// </summary>
    /// <param name="messageId">Идентификатор сообщения для изменения или дедупликации.</param>
    /// <param name="actorId">Идентификатор участника, от имени которого изменяются данные.</param>
    /// <param name="actorCategory">Категория участника: пользователь, администратор или система.</param>
    /// <returns>Успешное значение либо доменная ошибка.</returns>
    public Result<TicketMessage, DomainError> DeleteMessage(Guid messageId, Guid actorId, string actorCategory)
    {
        if (Status == TicketStatus.Closed && actorCategory != "admin")
        {
            return Result.Failure<TicketMessage, DomainError>(SupportErrors.TicketClosed());
        }

        var message = this.messages.Find(m => m.Id == messageId);
        if (message is null || (actorCategory != "admin" && message.AuthorId != actorId))
        {
            return Result.Failure<TicketMessage, DomainError>(SupportErrors.NotFound());
        }

        var result = message.Delete();
        if (result.IsFailure)
        {
            return Result.Failure<TicketMessage, DomainError>(result.Error);
        }

        this.events.Add(new("ticket.message_deleted.v1", Id, message.Id, ActorCategory: actorCategory));
        return Result.Success<TicketMessage, DomainError>(message);
    }

    private void SetStatus(TicketStatus status, string actor)
    {
        var previous = Status;
        Status = status;
        this.events.Add(new("ticket.status_changed.v1", Id, ActorCategory: actor, PreviousStatus: previous,
            Status: status));
    }
}
