using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Domain.ValueObjects;

/// <summary>
/// Ошибки операций пароля с устойчивыми кодами для клиентов.
/// </summary>
public static class RawPasswordErrors
{
    /// <summary>
    /// Возвращает ошибку: Пароль должен содержать минимум 8 символов.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError PasswordTooShort() => DomainError.Validation("password_too_short",
        "Пароль должен содержать минимум 8 символов", "password");

    /// <summary>
    /// Возвращает ошибку: Пароль должен содержать строчную букву.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError PasswordMissingLowercase() => DomainError.Validation("password_missing_lowercase",
        "Пароль должен содержать строчную букву", "password");

    /// <summary>
    /// Возвращает ошибку: Пароль должен содержать цифру.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError PasswordMissingDigit() =>
        DomainError.Validation("password_missing_digit", "Пароль должен содержать цифру", "password");
}
