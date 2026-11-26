using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Domain.ValueObjects;

/// <summary>
/// Ошибки операций адреса электронной почты с устойчивыми кодами для клиентов.
/// </summary>
public static class EmailErrors
{
    /// <summary>
    /// Возвращает ошибку: Некорректный формат email.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError InvalidEmail() =>
        DomainError.Validation("invalid_email", "Некорректный формат email", "email");
}
