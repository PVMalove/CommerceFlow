using System.Text.Json;

namespace ProductsFlow.Kernel.Domain.Errors;

/// <summary>
/// Непустой набор ошибок валидации с единым представлением для транспорта.
/// </summary>
public sealed record DomainErrorList : DomainError
{
    /// <summary>
    /// Непустой снимок вложенных ошибок валидации.
    /// </summary>
    public IReadOnlyList<DomainError> Errors
    {
        get;
    }

    internal DomainErrorList(IReadOnlyList<DomainError> errors) : base("general_multiple_validation_errors",
        "Обнаружены множественные ошибки валидации", ErrorType.Validation) => Errors = errors.ToArray();

    /// <summary>
    /// Объединяет непустой набор ошибок валидации, раскрывая вложенные списки.
    /// </summary>
    /// <param name="errors">Непустая последовательность ошибок валидации; вложенные списки раскрываются.</param>
    /// <returns>Единственная ошибка либо плоский список ошибок; пустой набор запрещён.</returns>
    /// <exception cref="ArgumentException">Последовательность пуста либо содержит ошибку, не относящуюся к валидации.</exception>
    public static DomainError Of(IEnumerable<DomainError> errors)
    {
        var flat = errors.SelectMany(error => error is DomainErrorList list ? list.Errors : [error]).ToArray();
        if (flat.Length == 0 || flat.Any(error => error.Type != ErrorType.Validation))
        {
            throw new ArgumentException("A non-empty collection of validation errors is required", nameof(errors));
        }

        return flat.Length == 1 ? flat[0] : new DomainErrorList(flat);
    }

    /// <summary>
    /// Кодирует непустой набор ошибок валидации в JSON.
    /// </summary>
    /// <returns>JSON-объект с непустым массивом ошибок.</returns>
    public override string Serialize() => JsonSerializer.Serialize(new Dictionary<string, object?>
        { ["errors"] = Errors.Select(error => error.ToJson()).ToArray() });
}
