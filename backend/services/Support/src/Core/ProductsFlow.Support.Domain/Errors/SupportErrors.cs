using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Support.Domain.Errors;

/// <summary>
/// Ошибки обращений и сообщений службы поддержки.
/// </summary>
public static class SupportErrors
{
    /// <summary>
    /// Возвращает ошибку пустого идентификатора обращения.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_ticket_id</c>.</returns>
    public static DomainError InvalidTicketId() =>
        DomainError.Validation("invalid_ticket_id", "Идентификатор обращения не может быть пустым", "ticket_id");

    /// <summary>
    /// Возвращает ошибку пустого идентификатора сообщения.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_message_id</c>.</returns>
    public static DomainError InvalidMessageId() =>
        DomainError.Validation("invalid_message_id", "Идентификатор сообщения не может быть пустым", "message_id");

    /// <summary>
    /// Возвращает ошибку пустого идентификатора автора.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_author_id</c>.</returns>
    public static DomainError InvalidAuthorId() =>
        DomainError.Validation("invalid_author_id", "Идентификатор автора не может быть пустым", "author_id");

    /// <summary>
    /// Возвращает ошибку недопустимой категории участника операции.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_actor_category</c>.</returns>
    public static DomainError InvalidActorCategory() =>
        DomainError.Validation("invalid_actor_category", "Недопустимая категория участника операции", "actor_category");

    /// <summary>
    /// Возвращает ошибку: Тема обращения должна содержать от 1 до 200 символов.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError InvalidSubject() => DomainError.Validation("invalid_subject",
        "Тема обращения должна содержать от 1 до 200 символов", "subject");

    /// <summary>
    /// Возвращает ошибку: Сообщение должно содержать от 1 до 10000 символов.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError InvalidFirstMessage() => DomainError.Validation("invalid_first_message",
        "Сообщение должно содержать от 1 до 10000 символов", "first_message");

    /// <summary>
    /// Возвращает ошибку: Сообщение должно содержать от 1 до 10000 символов.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError InvalidBody() =>
        DomainError.Validation("invalid_body", "Сообщение должно содержать от 1 до 10000 символов", "body");

    /// <summary>
    /// Возвращает ошибку: Тикет закрыт.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError TicketClosed() => DomainError.Conflict("ticket_closed", "Тикет закрыт");

    /// <summary>
    /// Возвращает ошибку: Недопустимый переход статуса тикета.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError InvalidStatus() =>
        DomainError.Conflict("invalid_status_transition", "Недопустимый переход статуса тикета");

    /// <summary>
    /// Возвращает ошибку: Сообщение не найдено.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError NotFound() => DomainError.NotFound("message_not_found", "Сообщение не найдено");

    /// <summary>
    /// Возвращает ошибку: Сообщение нельзя изменить.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError Immutable() => DomainError.Conflict("message_immutable", "Сообщение нельзя изменить");

    /// <summary>
    /// Возвращает ошибку повторного удаления сообщения.
    /// </summary>
    /// <returns>Конфликт с кодом <c>message_already_deleted</c>.</returns>
    public static DomainError AlreadyDeleted() =>
        DomainError.Conflict("message_already_deleted", "Сообщение уже удалено");
}
