using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Support.Application.Errors;

/// <summary>
/// Устойчивые прикладные ошибки сценариев приёма обращений (intake) и выдачи Telegram-кодов.
/// </summary>
public static class SupportApplicationErrors
{
    /// <summary>
    /// Возвращает ошибку отсутствующей заявки приёма обращения.
    /// </summary>
    /// <returns>Ошибка с кодом <c>intake_not_found</c>.</returns>
    public static DomainError IntakeNotFound() =>
        DomainError.NotFound("intake_not_found", "Заявка обращения не найдена");

    /// <summary>
    /// Возвращает ошибку отклонения заявки приёма (например, пользователь удалён).
    /// </summary>
    /// <returns>Ошибка конфликта с кодом <c>intake_rejected</c>.</returns>
    public static DomainError IntakeRejected() =>
        DomainError.Conflict("intake_rejected", "Заявка обращения отклонена");

    /// <summary>
    /// Возвращает ошибку невозможности выдать одноразовый код привязки Telegram.
    /// </summary>
    /// <returns>Ошибка конфликта с кодом <c>telegram_grant_unavailable</c>.</returns>
    public static DomainError TelegramGrantUnavailable() =>
        DomainError.Conflict("telegram_grant_unavailable", "Не удалось выдать код привязки Telegram");
}
