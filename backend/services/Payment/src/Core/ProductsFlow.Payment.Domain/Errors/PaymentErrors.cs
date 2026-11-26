using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Payment.Domain.Errors;

/// <summary>
/// Ошибки операций авторизации платежа с устойчивыми кодами для клиентов.
/// </summary>
public static class PaymentErrors
{
    /// <summary>
    /// Возвращает ошибку: Сумма авторизации должна быть положительной.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError InvalidAmount() =>
        DomainError.Validation("invalid_amount", "Сумма авторизации должна быть положительной", "amount");

    /// <summary>
    /// Возвращает ошибку для отсутствующего или пустого ключа идемпотентности.
    /// </summary>
    /// <returns>Ошибка валидации ключа операции.</returns>
    public static DomainError InvalidIdempotencyKey() =>
        DomainError.Validation("invalid_idempotency_key", "Требуется ключ идемпотентности операции", "idempotency_key");

    /// <summary>
    /// Возвращает ошибку: Операция недопустима для текущего статуса авторизации.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError InvalidAuthorizationState() => DomainError.Conflict("invalid_authorization_state",
        "Операция недопустима для текущего статуса авторизации");

    /// <summary>
    /// Возвращает ошибку: Результат предыдущего capture не подтверждён — требуется сверка.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError CapturePendingReconciliation() => DomainError.Conflict("capture_pending_reconciliation",
        "Результат предыдущего capture не подтверждён — требуется сверка");

    /// <summary>
    /// Возвращает ошибку: Авторизация платежа не найдена.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError AuthorizationNotFound() =>
        DomainError.NotFound("authorization_not_found", "Авторизация платежа не найдена");
    
    /// <summary>
    /// Возвращает ошибку неинициализированной метки времени доменного события.
    /// </summary>
    /// <returns>Ошибка валидации поля <c>occurred_at</c>.</returns>
    public static DomainError InvalidTimestamp()
    {
        return DomainError.Validation(
            "invalid_timestamp",
            "Время операции должно быть явно задано",
            "occurred_at");
    }
}
