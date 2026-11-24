namespace ProductsFlow.Kernel.Domain.Errors;

/// <summary>
/// Категории доменных ошибок для выбора статуса ответа.
/// </summary>
public enum ErrorType
{
    /// <summary>
    /// Входные данные нарушают правила валидации.
    /// </summary>
    Validation,

    /// <summary>
    /// Запрошенная запись или операция не найдена.
    /// </summary>
    NotFound,

    /// <summary>
    /// Операция конфликтует с текущим состоянием.
    /// </summary>
    Conflict,

    /// <summary>
    /// Участник не имеет права выполнять операцию.
    /// </summary>
    Forbidden,

    /// <summary>
    /// Подтверждённый участник отсутствует.
    /// </summary>
    Unauthorized,

    /// <summary>
    /// Операция завершилась прикладной проблемой.
    /// </summary>
    Problem,

    /// <summary>
    /// Операция завершилась ошибкой.
    /// </summary>
    Failure
}
