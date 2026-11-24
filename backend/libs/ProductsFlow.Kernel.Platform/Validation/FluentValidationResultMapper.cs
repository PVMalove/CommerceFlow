using FluentValidation.Results;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Kernel.Platform.Validation;

/// <summary>
/// Преобразует список ошибок <see cref="ValidationFailure"/> из FluentValidation в единый <see cref="DomainError"/>
/// (или <see cref="DomainErrorList"/> при нескольких ошибках категории <see cref="ErrorType.Validation"/>).
/// </summary>
public static class FluentValidationResultMapper
{
    /// <summary>
    /// Конвертирует непустой набор отказов FluentValidation в <see cref="DomainError"/>,
    /// извлекая исходные ошибки из <see cref="ValidationFailure.CustomState"/> без десериализации строк.
    /// </summary>
    /// <param name="failures">Непустой список нарушений правил валидации.</param>
    /// <returns>Одиночная ошибка либо агрегированный <see cref="DomainErrorList"/>.</returns>
    public static DomainError ToDomainError(IReadOnlyList<ValidationFailure> failures)
    {
        ArgumentNullException.ThrowIfNull(failures);
        if (failures.Count == 0)
        {
            throw new ArgumentException("At least one validation failure is required.", nameof(failures));
        }

        if (failures.Count == 1)
        {
            return ExtractError(failures[0]);
        }

        var errors = new DomainError[failures.Count];
        DomainError? firstNonValidation = null;
        for (var index = 0; index < failures.Count; index++)
        {
            var error = ExtractError(failures[index]);
            errors[index] = error;
            if (firstNonValidation is null && error.Type != ErrorType.Validation)
            {
                firstNonValidation = error;
            }
        }

        return firstNonValidation ?? DomainErrorList.Of(errors);
    }

    private static DomainError ExtractError(ValidationFailure failure)
    {
        if (failure.CustomState is DomainError domainError)
        {
            return domainError;
        }

        var code = string.IsNullOrWhiteSpace(failure.ErrorCode) ? "validation_error" : failure.ErrorCode;
        var field = string.IsNullOrWhiteSpace(failure.PropertyName) ? null : failure.PropertyName;
        return DomainError.Validation(code, failure.ErrorMessage, field);
    }
}
