using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Kernel.Platform.Http;

/// <summary>
/// Преобразование доменных ошибок в HTTP-ответы.
/// </summary>
public static class ApiErrors
{
    /// <summary>
    /// Сопоставляет категорию доменной ошибки с кодом HTTP-ответа.
    /// </summary>
    /// <param name="type">Категория <see cref="ErrorType"/> для выбора HTTP-статуса.</param>
    /// <returns>Код HTTP-ответа, соответствующий категории ошибки.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Категория ошибки не поддерживается.</exception>
    public static int StatusCode(ErrorType type) => type switch
    {
        ErrorType.Validation or ErrorType.Problem => 400,
        ErrorType.NotFound => 404,
        ErrorType.Conflict => 409,
        ErrorType.Forbidden => 403,
        ErrorType.Unauthorized => 401,
        ErrorType.Failure => 500,
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    /// <summary>
    /// Преобразует доменную ошибку в тело HTTP-ответа, включая детали валидации.
    /// </summary>
    /// <param name="error">Ошибка с кодом, категорией и необязательным полем валидации.</param>
    /// <returns>Конверт ошибки с кодом, описанием и необязательными деталями валидации.</returns>
    public static ErrorResponse FromDomain(DomainError error) => new(new(error.Code, error.Description,
        error is DomainErrorList list
            ? list.Errors.Select(e => new ErrorDetail(e.InvalidField, e.Description)).ToArray()
            : null));
}
