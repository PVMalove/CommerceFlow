using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Support.Application.Tickets;

/// <summary>
/// Содержит устойчивые ошибки доступа и записи обращения.
/// </summary>
public static class SupportTicketErrors
{
    /// <summary>
    /// Возвращает ошибку для отсутствующего или недоступного обращения.
    /// </summary>
    public static DomainError NotFound() => DomainError.NotFound("ticket_not_found", "Тикет не найден");

    /// <summary>
    /// Возвращает ошибку при отсутствии необходимых полномочий.
    /// </summary>
    public static DomainError Forbidden() => DomainError.Forbidden("forbidden", "Доступ запрещён");

    /// <summary>
    /// Возвращает конфликт при записи устаревшей версии.
    /// </summary>
    public static DomainError VersionConflict() => DomainError.Conflict("version_conflict", "Тикет уже обновлён");
}
