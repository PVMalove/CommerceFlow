using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Support.Domain.DomainEvents;
using ProductsFlow.Support.Domain.Entities;
using ProductsFlow.Support.Domain.Enums;
using ProductsFlow.Support.Domain.Errors;
using ProductsFlow.Support.Domain.Snapshots;
using ProductsFlow.Support.Domain.ValueObjects;

namespace ProductsFlow.Support.Domain.Aggregates;

/// <summary>
/// Корень агрегата обращения на базе <see cref="Entity{TId}"/>; контролирует сообщения, статусы и обезличивание.
/// Ленивый буфер событий обеспечивает 0 аллокаций списка при восстановлении (<see cref="Reconstitute"/>).
/// </summary>
public sealed class Ticket : Entity<TicketId>
{
    /// <summary>
    /// Текст системного сообщения, закрывающего обращение удалённого пользователя.
    /// </summary>
    public const string UserDeletedMessage = "[Пользователь удалён]";

    private readonly List<TicketMessage> messages;
    private List<TicketEvent>? eventsBuffer;

    private Ticket(TicketState state)
        : base(CreateTicketId(state))
    {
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
    /// Строго типизированный идентификатор обращения.
    /// </summary>
    public TicketId TicketId => base.Id;

    /// <summary>
    /// Идентификатор обращения (совместимый <see cref="Guid"/>-аксессор).
    /// </summary>
    public new Guid Id => base.Id.Value;

    /// <summary>
    /// Идентификатор автора; <c>null</c> означает обезличенную или системную запись.
    /// </summary>
    public Guid? AuthorId { get; private set; }

    /// <summary>
    /// Тема обращения.
    /// </summary>
    public string Subject { get; }

    /// <summary>
    /// Текущее состояние жизненного цикла.
    /// </summary>
    public TicketStatus Status { get; private set; }

    /// <summary>
    /// Время создания записи с часовым поясом.
    /// </summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>
    /// Сообщения обращения в порядке хранения.
    /// </summary>
    public IReadOnlyList<TicketMessage> Messages => this.messages.AsReadOnly();

    /// <summary>
    /// Накопленные доменные события; чтение не очищает буфер и не аллоцирует список при отсутствии событий.
    /// </summary>
    public IReadOnlyList<TicketEvent> Events =>
        this.eventsBuffer is null ? Array.Empty<TicketEvent>() : this.eventsBuffer.AsReadOnly();

    /// <summary>
    /// Возвращает накопленные события и очищает их внутренний буфер.
    /// </summary>
    /// <returns>Снимок накопленных событий; пустая коллекция при отсутствии событий. Буфер агрегата очищается.</returns>
    public IReadOnlyList<TicketEvent> PullEvents()
    {
        if (this.eventsBuffer is null || this.eventsBuffer.Count == 0)
        {
            return Array.Empty<TicketEvent>();
        }

        var snapshot = this.eventsBuffer.ToArray();
        this.eventsBuffer.Clear();
        return snapshot;
    }

    /// <summary>
    /// Создаёт обращение с первым сообщением после проверки автора, темы и текста.
    /// </summary>
    /// <param name="authorId">Непустой идентификатор автора обращения.</param>
    /// <param name="subject">Тема обращения; после удаления внешних пробелов содержит от 1 до 200 символов.</param>
    /// <param name="firstMessage">Первое сообщение; после удаления внешних пробелов содержит от 1 до 10000 символов.</param>
    /// <param name="utcNow">Явная метка времени UTC (если <c>null</c>, используется <see cref="TimeProvider.System"/>).</param>
    /// <returns>Успешное значение либо доменная ошибка.</returns>
    public static Result<Ticket, DomainError> Create(
        Guid authorId,
        string subject,
        string firstMessage,
        DateTimeOffset? utcNow = null)
    {
        var validSubject = TicketSubject.Create(subject);
        var validMessage = TicketMessageBody.Create(firstMessage, SupportErrors.InvalidFirstMessage());
        var errors = new List<DomainError>();
        if (authorId == Guid.Empty)
        {
            errors.Add(SupportErrors.InvalidAuthorId());
        }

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

        var id = TicketId.NewId().Value;
        var now = ResolveUtcNow(utcNow);
        var ticket = new Ticket(new(
            id,
            authorId,
            validSubject.Value.Value,
            TicketStatus.Open,
            [new(TicketMessageId.NewId().Value, id, authorId, validMessage.Value.Value, now, false, false)],
            now));

        ticket.AddEvent(new TicketEvent(
            SupportEventType.TicketCreated.Name,
            id,
            AuthorId: authorId,
            OccurredOnUtc: now));

        return Result.Success<Ticket, DomainError>(ticket);
    }

    /// <summary>
    /// Восстанавливает агрегат из доверенного снимка без повторного создания событий и без аллокации буфера событий.
    /// </summary>
    /// <param name="state">Доверенный снимок сохранённого состояния агрегата.</param>
    /// <returns>Восстановленный агрегат без накопленных событий прежних операций.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="state"/> равен <c>null</c>.</exception>
    /// <exception cref="ArgumentException">Пустой <c>Id</c> либо отсутствует/некорректно первое сообщение.</exception>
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
    /// <param name="authorId">Идентификатор автора сообщения.</param>
    /// <param name="body">Тело сообщения или текст, проверяемый операцией.</param>
    /// <param name="actorCategory">Категория участника: пользователь, администратор или система.</param>
    /// <param name="isSystem">Признак системного сообщения, недоступного для обычного редактирования.</param>
    /// <param name="utcNow">Явная метка времени UTC (если <c>null</c>, используется <see cref="TimeProvider.System"/>).</param>
    /// <returns>Успешное значение либо доменная ошибка.</returns>
    public Result<TicketMessage, DomainError> AddMessage(
        Guid authorId,
        string body,
        string actorCategory,
        bool isSystem = false,
        DateTimeOffset? utcNow = null)
    {
        if (Status == TicketStatus.Closed)
        {
            return Result.Failure<TicketMessage, DomainError>(SupportErrors.TicketClosed());
        }

        if (!SupportActorCategory.IsValid(actorCategory))
        {
            return Result.Failure<TicketMessage, DomainError>(SupportErrors.InvalidActorCategory());
        }

        var valid = TicketMessageBody.Create(body, SupportErrors.InvalidBody());
        if (valid.IsFailure)
        {
            return Result.Failure<TicketMessage, DomainError>(valid.Error);
        }

        var now = ResolveUtcNow(utcNow);
        var message = new TicketMessage(new(
            TicketMessageId.NewId().Value,
            Id,
            authorId,
            valid.Value.Value,
            now,
            isSystem,
            false));

        this.messages.Add(message);
        AddEvent(new TicketEvent(
            SupportEventType.MessageAdded.Name,
            Id,
            message.Id,
            ActorCategory: actorCategory,
            OccurredOnUtc: now));

        if (actorCategory == SupportActorCategory.User && authorId == AuthorId && Status == TicketStatus.Resolved)
        {
            SetStatus(TicketStatus.InProgress, actorCategory, now);
        }

        return Result.Success<TicketMessage, DomainError>(message);
    }

    /// <summary>
    /// Переводит обращение на следующий разрешённый этап и создаёт событие.
    /// </summary>
    /// <param name="status">Целевое состояние жизненного цикла.</param>
    /// <param name="actorCategory">Категория участника: пользователь, администратор или система.</param>
    /// <param name="utcNow">Явная метка времени UTC (если <c>null</c>, используется <see cref="TimeProvider.System"/>).</param>
    /// <returns>Успех либо доменная ошибка; при отказе состояние агрегата не изменяется.</returns>
    /// <exception cref="InvalidOperationException">Восстановленное обращение содержит неподдерживаемый исходный статус.</exception>
    public UnitResult<DomainError> ChangeStatus(
        TicketStatus status,
        string actorCategory,
        DateTimeOffset? utcNow = null)
    {
        if (Status == TicketStatus.Closed)
        {
            return UnitResult.Failure(SupportErrors.TicketClosed());
        }

        if (!SupportActorCategory.IsValid(actorCategory))
        {
            return UnitResult.Failure(SupportErrors.InvalidActorCategory());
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

        SetStatus(status, actorCategory, ResolveUtcNow(utcNow));
        return UnitResult.Success<DomainError>();
    }

    /// <summary>
    /// Убирает ссылки на удалённого пользователя и закрывает его незакрытое обращение с системным сообщением.
    /// </summary>
    /// <param name="userId">Идентификатор пользователя.</param>
    /// <param name="utcNow">Явная метка времени UTC (если <c>null</c>, используется <see cref="TimeProvider.System"/>).</param>
    /// <returns><c>true</c>, если удалённый пользователь был автором обращения; иначе <c>false</c>, даже если обезличены отдельные сообщения.</returns>
    public bool AnonymizeDeletedUser(Guid userId, DateTimeOffset? utcNow = null)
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

        var now = ResolveUtcNow(utcNow);
        SetStatus(TicketStatus.Closed, SupportActorCategory.System, now);
        var systemMessage = new TicketMessage(new(
            TicketMessageId.NewId().Value,
            Id,
            null,
            UserDeletedMessage,
            now,
            true,
            false));

        this.messages.Add(systemMessage);
        AddEvent(new TicketEvent(
            SupportEventType.MessageAdded.Name,
            Id,
            systemMessage.Id,
            ActorCategory: SupportActorCategory.System,
            OccurredOnUtc: now));

        return true;
    }

    /// <summary>
    /// Изменяет сообщение автора и создаёт событие; закрытое обращение запрещает редактирование.
    /// </summary>
    /// <param name="messageId">Идентификатор сообщения для изменения.</param>
    /// <param name="authorId">Идентификатор автора сообщения.</param>
    /// <param name="body">Тело сообщения или текст, проверяемый операцией.</param>
    /// <param name="actorCategory">Категория участника: пользователь, администратор или система.</param>
    /// <param name="utcNow">Явная метка времени UTC (если <c>null</c>, используется <see cref="TimeProvider.System"/>).</param>
    /// <returns>Успешное значение либо доменная ошибка.</returns>
    public Result<TicketMessage, DomainError> EditMessage(
        Guid messageId,
        Guid authorId,
        string body,
        string actorCategory,
        DateTimeOffset? utcNow = null)
    {
        if (Status == TicketStatus.Closed)
        {
            return Result.Failure<TicketMessage, DomainError>(SupportErrors.TicketClosed());
        }

        if (!SupportActorCategory.IsValid(actorCategory))
        {
            return Result.Failure<TicketMessage, DomainError>(SupportErrors.InvalidActorCategory());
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

        AddEvent(new TicketEvent(
            SupportEventType.MessageEdited.Name,
            Id,
            message.Id,
            ActorCategory: actorCategory,
            OccurredOnUtc: ResolveUtcNow(utcNow)));

        return Result.Success<TicketMessage, DomainError>(message);
    }

    /// <summary>
    /// Помечает сообщение удалённым с проверкой прав; администратор может удалять сообщения закрытого обращения.
    /// </summary>
    /// <param name="messageId">Идентификатор сообщения для удаления.</param>
    /// <param name="actorId">Идентификатор участника, от имени которого изменяются данные.</param>
    /// <param name="actorCategory">Категория участника: пользователь, администратор или система.</param>
    /// <param name="utcNow">Явная метка времени UTC (если <c>null</c>, используется <see cref="TimeProvider.System"/>).</param>
    /// <returns>Успешное значение либо доменная ошибка.</returns>
    public Result<TicketMessage, DomainError> DeleteMessage(
        Guid messageId,
        Guid actorId,
        string actorCategory,
        DateTimeOffset? utcNow = null)
    {
        if (!SupportActorCategory.IsValid(actorCategory))
        {
            return Result.Failure<TicketMessage, DomainError>(SupportErrors.InvalidActorCategory());
        }

        if (Status == TicketStatus.Closed && actorCategory != SupportActorCategory.Admin)
        {
            return Result.Failure<TicketMessage, DomainError>(SupportErrors.TicketClosed());
        }

        var message = this.messages.Find(m => m.Id == messageId);
        if (message is null || (actorCategory != SupportActorCategory.Admin && message.AuthorId != actorId))
        {
            return Result.Failure<TicketMessage, DomainError>(SupportErrors.NotFound());
        }

        var result = message.Delete();
        if (result.IsFailure)
        {
            return Result.Failure<TicketMessage, DomainError>(result.Error);
        }

        AddEvent(new TicketEvent(
            SupportEventType.MessageDeleted.Name,
            Id,
            message.Id,
            ActorCategory: actorCategory,
            OccurredOnUtc: ResolveUtcNow(utcNow)));

        return Result.Success<TicketMessage, DomainError>(message);
    }

    private void SetStatus(TicketStatus status, string actor, DateTimeOffset now)
    {
        var previous = Status;
        Status = status;
        AddEvent(new TicketEvent(
            SupportEventType.StatusChanged.Name,
            Id,
            ActorCategory: actor,
            PreviousStatus: previous,
            Status: status,
            OccurredOnUtc: now));
    }

    private void AddEvent(TicketEvent domainEvent)
    {
        this.eventsBuffer ??= [];
        this.eventsBuffer.Add(domainEvent);
    }

    private static DateTimeOffset ResolveUtcNow(DateTimeOffset? utcNow) =>
        utcNow ?? TimeProvider.System.GetUtcNow();

    private static TicketId CreateTicketId(TicketState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var idResult = TicketId.Create(state.Id);
        if (idResult.IsFailure)
        {
            throw new ArgumentException(idResult.Error.Description, nameof(state));
        }

        return idResult.Value;
    }
}
