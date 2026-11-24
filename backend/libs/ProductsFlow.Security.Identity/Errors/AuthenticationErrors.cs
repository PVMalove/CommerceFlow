using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Security.Identity.Errors;

/// <summary>
/// Безопасные отказы аутентификации без содержимого токена или деталей криптографической проверки.
/// </summary>
public static class AuthenticationErrors
{
    /// <summary>
    /// Возвращает отказ проверки предъявленного токена.
    /// </summary>
    /// <returns>Ошибка категории Unauthorized с устойчивым кодом <c>UNAUTHORIZED</c>.</returns>
    public static DomainError InvalidToken() => DomainError.Unauthorized("UNAUTHORIZED", "Не удалось проверить токен");
}
