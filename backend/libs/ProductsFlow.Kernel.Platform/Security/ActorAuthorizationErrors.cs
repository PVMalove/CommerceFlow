using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Kernel.Platform.Security;

/// <summary>
/// Ошибки операций проверки прав доступа с устойчивыми кодами для клиентов.
/// </summary>
public static class ActorAuthorizationErrors
{
    /// <summary>
    /// Возвращает ошибку: Доступ только для администраторов.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError Forbidden() => DomainError.Forbidden("FORBIDDEN", "Доступ только для администраторов!");
}
