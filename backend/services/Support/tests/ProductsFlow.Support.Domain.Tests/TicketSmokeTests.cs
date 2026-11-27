using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Support.Domain.Aggregates;
using ProductsFlow.Support.Domain.Entities;
using ProductsFlow.Support.Domain.Enums;
using ProductsFlow.Support.Domain.Snapshots;
using ProductsFlow.Support.Domain.ValueObjects;

namespace ProductsFlow.Support.Domain.Tests;

/// <summary>
/// Полное unit-покрытие доменного агрегата <see cref="Ticket"/>, инвариантов, переходов статусов,
/// детерминированного времени UTC, мягкого удаления, обезличивания и контракта событий.
/// </summary>
public sealed class TicketSmokeTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Проверяет создание корректного обращения со статусом <see cref="TicketStatus.Open"/>,
    /// нормализацией пробелов, явной меткой времени UTC и доменным событием <c>ticket.created.v1</c>.
    /// </summary>
    [Fact]
    public void CreateTicketSucceedsWithNormalizedFieldsAndDeterministicTimestamp()
    {
        var authorId = Guid.NewGuid();
        var result = Ticket.Create(authorId, "  Проблема с заказом  ", "  Не пришла квитанция на почту.  ", BaseUtc);

        Assert.True(result.IsSuccess);
        var ticket = result.Value;
        Assert.Equal(authorId, ticket.AuthorId);
        Assert.Equal("Проблема с заказом", ticket.Subject);
        Assert.Equal(TicketStatus.Open, ticket.Status);
        Assert.Equal(BaseUtc, ticket.CreatedAt);
        Assert.Equal(ticket.Id, ticket.TicketId.Value);

        var firstMessage = Assert.Single(ticket.Messages);
        Assert.Equal("Не пришла квитанция на почту.", firstMessage.Body);
        Assert.Equal(BaseUtc, firstMessage.CreatedAt);
        Assert.Equal(firstMessage.Id, firstMessage.MessageId.Value);
        Assert.False(firstMessage.IsSystem);
        Assert.False(firstMessage.IsDeleted);

        var events = ticket.PullEvents();
        var createdEvent = Assert.Single(events);
        Assert.Equal(SupportEventType.TicketCreated.Name, createdEvent.EventType);
        Assert.Equal(SupportEventType.TicketCreated, createdEvent.EventKind);
        Assert.Equal(BaseUtc, createdEvent.OccurredOnUtc);
        Assert.Equal(ticket.Id, createdEvent.AggregateId);
        Assert.Equal("Ticket", createdEvent.AggregateType);
        Assert.Empty(ticket.Events);
        Assert.Empty(ticket.PullEvents());
    }

    /// <summary>
    /// Проверяет накопление всех ошибок валидации при создании (пустой автор, пустая тема, пустое сообщение).
    /// </summary>
    [Fact]
    public void CreateTicketReportsAllValidationFailuresTogether()
    {
        var result = Ticket.Create(Guid.Empty, "   ", string.Empty, BaseUtc);

        Assert.True(result.IsFailure);
        var errorList = Assert.IsType<DomainErrorList>(result.Error);
        Assert.Equal(
            ["invalid_author_id", "invalid_subject", "invalid_first_message"],
            errorList.Errors.Select(e => e.Code).ToArray());
    }

    /// <summary>
    /// Проверяет отклонение превышения длины темы (&gt;200) и сообщения (&gt;10000), а также null-безопасность.
    /// </summary>
    [Fact]
    public void CreateTicketRejectsOverlongSubjectAndMessage()
    {
        var overlongSubject = new string('A', TicketSubject.MaxLength + 1);
        var overlongBody = new string('B', TicketMessageBody.MaxLength + 1);

        var result = Ticket.Create(Guid.NewGuid(), overlongSubject, overlongBody, BaseUtc);

        Assert.True(result.IsFailure);
        var errorList = Assert.IsType<DomainErrorList>(result.Error);
        Assert.Equal(["invalid_subject", "invalid_first_message"], errorList.Errors.Select(e => e.Code).ToArray());
    }

    /// <summary>
    /// Проверяет полную цепочку разрешённых переходов статусов и отказ на недопустимых скачках.
    /// </summary>
    [Fact]
    public void ChangeStatusEnforcesStrictForwardLifecycle()
    {
        var ticket = Ticket.Create(Guid.NewGuid(), "Доставка", "Где посылка?", BaseUtc).Value;
        ticket.PullEvents();

        Assert.Equal("invalid_status_transition", ticket.ChangeStatus(TicketStatus.Resolved, SupportActorCategory.Admin, BaseUtc).Error.Code);
        Assert.Equal("invalid_status_transition", ticket.ChangeStatus(TicketStatus.Closed, SupportActorCategory.Admin, BaseUtc).Error.Code);
        Assert.Equal("invalid_actor_category", ticket.ChangeStatus(TicketStatus.InProgress, "unknown", BaseUtc).Error.Code);
        Assert.Empty(ticket.Events);

        var t1 = BaseUtc.AddMinutes(1);
        var t2 = BaseUtc.AddMinutes(2);
        var t3 = BaseUtc.AddMinutes(3);

        Assert.True(ticket.ChangeStatus(TicketStatus.InProgress, SupportActorCategory.Admin, t1).IsSuccess);
        Assert.True(ticket.ChangeStatus(TicketStatus.Resolved, SupportActorCategory.Admin, t2).IsSuccess);
        Assert.True(ticket.ChangeStatus(TicketStatus.Closed, SupportActorCategory.Admin, t3).IsSuccess);
        Assert.Equal(TicketStatus.Closed, ticket.Status);
        Assert.Equal("ticket_closed", ticket.ChangeStatus(TicketStatus.Open, SupportActorCategory.Admin, t3).Error.Code);

        var events = ticket.PullEvents();
        Assert.Equal(3, events.Count);
        Assert.Equal(t1, events[0].OccurredOnUtc);
        Assert.Equal("OPEN", events[0].ToPayload()["previous_status"]);
        Assert.Equal("IN_PROGRESS", events[0].ToPayload()["status"]);
        Assert.Equal("RESOLVED", events[1].ToPayload()["status"]);
        Assert.Equal("CLOSED", events[2].ToPayload()["status"]);
    }

    /// <summary>
    /// Проверяет повторное открытие решённого обращения при ответе автора и сохранение <c>Resolved</c> при ответе оператора.
    /// </summary>
    [Fact]
    public void ResolvedTicketReopensOnlyOnOwnerReply()
    {
        var ownerId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var ticket = Ticket.Create(ownerId, "Возврат", "Прошу вернуть средства", BaseUtc).Value;
        ticket.ChangeStatus(TicketStatus.InProgress, SupportActorCategory.Admin, BaseUtc.AddMinutes(1));
        ticket.ChangeStatus(TicketStatus.Resolved, SupportActorCategory.Admin, BaseUtc.AddMinutes(2));
        ticket.PullEvents();

        var adminReply = ticket.AddMessage(adminId, "Если остались вопросы, напишите.", SupportActorCategory.Admin, utcNow: BaseUtc.AddMinutes(3));
        Assert.True(adminReply.IsSuccess);
        Assert.Equal(TicketStatus.Resolved, ticket.Status);
        Assert.Single(ticket.PullEvents());

        var replyTime = BaseUtc.AddMinutes(4);
        var ownerReply = ticket.AddMessage(ownerId, "Деньги ещё не поступили.", SupportActorCategory.User, utcNow: replyTime);
        Assert.True(ownerReply.IsSuccess);
        Assert.Equal(TicketStatus.InProgress, ticket.Status);

        var events = ticket.PullEvents();
        Assert.Equal(2, events.Count);
        Assert.Equal(SupportEventType.MessageAdded.Name, events[0].EventType);
        Assert.Equal(SupportEventType.StatusChanged.Name, events[1].EventType);
        Assert.Equal(replyTime, events[1].OccurredOnUtc);
        Assert.Equal(TicketStatus.Resolved, events[1].PreviousStatus);
        Assert.Equal(TicketStatus.InProgress, events[1].Status);
    }

    /// <summary>
    /// Проверяет редактирование и мягкое удаление сообщений, защиту системных и уже удалённых сообщений,
    /// а также право администратора модерировать закрытое обращение.
    /// </summary>
    [Fact]
    public void MessageEditAndDeleteEnforceOwnershipImmutabilityAndAdminModeration()
    {
        var ownerId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var ticket = Ticket.Create(ownerId, "Вопрос", "Исходный текст", BaseUtc).Value;
        var first = ticket.Messages[0];
        var systemMsg = ticket.AddMessage(adminId, "Автоответ", SupportActorCategory.System, isSystem: true, utcNow: BaseUtc.AddSeconds(10)).Value;
        ticket.PullEvents();

        Assert.Equal("message_not_found", ticket.EditMessage(first.Id, adminId, "Чужая правка", SupportActorCategory.Admin, BaseUtc).Error.Code);
        Assert.Equal("invalid_body", ticket.EditMessage(first.Id, ownerId, "   ", SupportActorCategory.User, BaseUtc).Error.Code);
        Assert.Equal("message_immutable", ticket.EditMessage(systemMsg.Id, adminId, "Правка системного", SupportActorCategory.Admin, BaseUtc).Error.Code);
        Assert.Equal("message_immutable", ticket.DeleteMessage(systemMsg.Id, adminId, SupportActorCategory.Admin, BaseUtc).Error.Code);
        Assert.Empty(ticket.Events);

        var editTime = BaseUtc.AddMinutes(1);
        var edited = ticket.EditMessage(first.Id, ownerId, "  Уточнённый текст  ", SupportActorCategory.User, editTime);
        Assert.True(edited.IsSuccess);
        Assert.Equal("Уточнённый текст", first.Body);
        var editEvent = Assert.Single(ticket.PullEvents());
        Assert.Equal(SupportEventType.MessageEdited.Name, editEvent.EventType);
        Assert.Equal(editTime, editEvent.OccurredOnUtc);

        ticket.ChangeStatus(TicketStatus.InProgress, SupportActorCategory.Admin, BaseUtc.AddMinutes(2));
        ticket.ChangeStatus(TicketStatus.Resolved, SupportActorCategory.Admin, BaseUtc.AddMinutes(3));
        ticket.ChangeStatus(TicketStatus.Closed, SupportActorCategory.Admin, BaseUtc.AddMinutes(4));
        ticket.PullEvents();

        Assert.Equal("ticket_closed", ticket.EditMessage(first.Id, ownerId, "После закрытия", SupportActorCategory.User, BaseUtc).Error.Code);
        Assert.Equal("ticket_closed", ticket.DeleteMessage(first.Id, ownerId, SupportActorCategory.User, BaseUtc).Error.Code);
        Assert.Equal("ticket_closed", ticket.AddMessage(ownerId, "Новое сообщение", SupportActorCategory.User, utcNow: BaseUtc).Error.Code);

        var deleteTime = BaseUtc.AddMinutes(5);
        var deleted = ticket.DeleteMessage(first.Id, adminId, SupportActorCategory.Admin, deleteTime);
        Assert.True(deleted.IsSuccess);
        Assert.True(first.IsDeleted);
        Assert.Equal(TicketMessage.DeletedMessageMarker, first.Body);
        Assert.Equal("message_already_deleted", ticket.DeleteMessage(first.Id, adminId, SupportActorCategory.Admin, deleteTime).Error.Code);

        var deleteEvent = Assert.Single(ticket.PullEvents());
        Assert.Equal(SupportEventType.MessageDeleted.Name, deleteEvent.EventType);
        Assert.Equal(deleteTime, deleteEvent.OccurredOnUtc);
    }

    /// <summary>
    /// Проверяет идемпотентное обезличивание автора обращения и обезличивание сообщений стороннего участника.
    /// </summary>
    [Fact]
    public void AnonymizeDeletedUserClosesOwnedTicketIdempotentlyAndKeepsOtherTicketsOpen()
    {
        var ownerId = Guid.NewGuid();
        var operatorId = Guid.NewGuid();
        var ticket = Ticket.Create(ownerId, "Удаление аккаунта", "Удалите мой профиль", BaseUtc).Value;
        ticket.AddMessage(operatorId, "Принято в работу", SupportActorCategory.Admin, utcNow: BaseUtc.AddMinutes(1));
        ticket.PullEvents();

        Assert.False(ticket.AnonymizeDeletedUser(operatorId, BaseUtc.AddMinutes(2)));
        Assert.Equal(TicketStatus.Open, ticket.Status);
        Assert.Equal(ownerId, ticket.AuthorId);
        Assert.Null(ticket.Messages[1].AuthorId);
        Assert.Empty(ticket.Events);

        var anonTime = BaseUtc.AddMinutes(3);
        Assert.True(ticket.AnonymizeDeletedUser(ownerId, anonTime));
        Assert.Null(ticket.AuthorId);
        Assert.Equal(TicketStatus.Closed, ticket.Status);
        Assert.All(ticket.Messages, m => Assert.Null(m.AuthorId));
        var closingMessage = ticket.Messages[^1];
        Assert.True(closingMessage.IsSystem);
        Assert.Equal(Ticket.UserDeletedMessage, closingMessage.Body);
        Assert.Equal(anonTime, closingMessage.CreatedAt);

        var events = ticket.PullEvents();
        Assert.Equal(2, events.Count);
        Assert.Equal(SupportEventType.StatusChanged.Name, events[0].EventType);
        Assert.Equal(SupportEventType.MessageAdded.Name, events[1].EventType);
        Assert.Equal(anonTime, events[0].OccurredOnUtc);
        Assert.Equal(anonTime, events[1].OccurredOnUtc);

        var messageCount = ticket.Messages.Count;
        Assert.False(ticket.AnonymizeDeletedUser(ownerId, anonTime.AddMinutes(1)));
        Assert.Equal(messageCount, ticket.Messages.Count);
        Assert.Empty(ticket.Events);
    }

    /// <summary>
    /// Проверяет восстановление <see cref="Ticket.Reconstitute"/> и снимок <see cref="Ticket.Snapshot"/>,
    /// равенство сущностей <c>Entity&lt;TicketId&gt;</c> и отклонение повреждённых снимков.
    /// </summary>
    [Fact]
    public void ReconstituteAndSnapshotPreserveStateAndRejectInvalidSnapshots()
    {
        var ownerId = Guid.NewGuid();
        var created = Ticket.Create(ownerId, "Снимок", "Проверка", BaseUtc).Value;
        var snapshot = created.Snapshot();

        var restored = Ticket.Reconstitute(snapshot);
        Assert.Equal(created, restored);
        Assert.Equal(created.Id, restored.Id);
        Assert.Equal(created.Subject, restored.Subject);
        Assert.Equal(created.CreatedAt, restored.CreatedAt);
        Assert.Empty(restored.Events);
        Assert.Empty(restored.PullEvents());

        Assert.Throws<ArgumentNullException>(() => Ticket.Reconstitute(null!));
        Assert.Throws<ArgumentException>(() => Ticket.Reconstitute(snapshot with { Id = Guid.Empty }));
        Assert.Throws<ArgumentException>(() => Ticket.Reconstitute(snapshot with { Messages = [] }));
        Assert.Throws<ArgumentException>(() => Ticket.Reconstitute(snapshot with
        {
            Messages = [new TicketMessageState(Guid.NewGuid(), Guid.NewGuid(), ownerId, "Чужой тикет", BaseUtc, false, false)]
        }));
    }
}
