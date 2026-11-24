using System.Text.Json;

namespace ProductsFlow.Kernel.Domain.Errors;

/// <summary>
/// Ошибка доменной операции с кодом, категорией и необязательным полем валидации.
/// </summary>
public record DomainError
{
    /// <summary>
    /// Создаёт ошибку с устойчивым кодом и категорией.
    /// </summary>
    /// <param name="code">Код для программной обработки.</param>
    /// <param name="description">Описание для клиента.</param>
    /// <param name="type">Категория ошибки.</param>
    /// <param name="invalidField">Поле с ошибкой либо <c>null</c> для ошибки операции.</param>
    protected DomainError(string code, string description, ErrorType type, string? invalidField = null)
    {
        Code = code;
        Description = description;
        Type = type;
        InvalidField = invalidField;
    }

    /// <summary>
    /// Устойчивый код для программной обработки.
    /// </summary>
    public string Code
    {
        get;
        init;
    }

    /// <summary>
    /// Описание ошибки для клиента.
    /// </summary>
    public string Description
    {
        get;
        init;
    }

    /// <summary>
    /// Категория ошибки для выбора статуса ответа.
    /// </summary>
    public ErrorType Type
    {
        get;
        init;
    }

    /// <summary>
    /// Поле с ошибкой либо <c>null</c> для ошибки операции.
    /// </summary>
    public string? InvalidField
    {
        get;
        init;
    }

    /// <summary>
    /// Создаёт ошибку нарушения правил валидации.
    /// </summary>
    /// <param name="code">Устойчивый код для программной обработки.</param>
    /// <param name="description">Описание для клиента.</param>
    /// <param name="invalidField">Поле с ошибкой либо <c>null</c> для ошибки операции.</param>
    /// <returns>Ошибка категории <see cref="ErrorType.Validation"/>.</returns>
    public static DomainError Validation(string code, string description, string? invalidField = null) =>
        new(code, description, ErrorType.Validation, invalidField);

    /// <summary>
    /// Создаёт ошибку отсутствия запрошенного объекта.
    /// </summary>
    /// <param name="code">Устойчивый код для программной обработки.</param>
    /// <param name="description">Описание для клиента.</param>
    /// <param name="invalidField">Поле с ошибкой либо <c>null</c> для ошибки операции.</param>
    /// <returns>Ошибка категории <see cref="ErrorType.NotFound"/>.</returns>
    public static DomainError NotFound(string code, string description, string? invalidField = null) =>
        new(code, description, ErrorType.NotFound, invalidField);

    /// <summary>
    /// Создаёт ошибку конфликта с текущим состоянием.
    /// </summary>
    /// <param name="code">Устойчивый код для программной обработки.</param>
    /// <param name="description">Описание для клиента.</param>
    /// <param name="invalidField">Поле с ошибкой либо <c>null</c> для ошибки операции.</param>
    /// <returns>Ошибка категории <see cref="ErrorType.Conflict"/>.</returns>
    public static DomainError Conflict(string code, string description, string? invalidField = null) =>
        new(code, description, ErrorType.Conflict, invalidField);

    /// <summary>
    /// Создаёт ошибку отказа в доступе.
    /// </summary>
    /// <param name="code">Устойчивый код для программной обработки.</param>
    /// <param name="description">Описание для клиента.</param>
    /// <param name="invalidField">Поле с ошибкой либо <c>null</c> для ошибки операции.</param>
    /// <returns>Ошибка категории <see cref="ErrorType.Forbidden"/>.</returns>
    public static DomainError Forbidden(string code, string description, string? invalidField = null) =>
        new(code, description, ErrorType.Forbidden, invalidField);

    /// <summary>
    /// Создаёт ошибку отсутствия аутентификации.
    /// </summary>
    /// <param name="code">Устойчивый код для программной обработки.</param>
    /// <param name="description">Описание для клиента.</param>
    /// <param name="invalidField">Поле с ошибкой либо <c>null</c> для ошибки операции.</param>
    /// <returns>Ошибка категории <see cref="ErrorType.Unauthorized"/>.</returns>
    public static DomainError Unauthorized(string code, string description, string? invalidField = null) =>
        new(code, description, ErrorType.Unauthorized, invalidField);

    /// <summary>
    /// Создаёт ошибку некорректного запроса.
    /// </summary>
    /// <param name="code">Устойчивый код для программной обработки.</param>
    /// <param name="description">Описание для клиента.</param>
    /// <param name="invalidField">Поле с ошибкой либо <c>null</c> для ошибки операции.</param>
    /// <returns>Ошибка категории <see cref="ErrorType.Problem"/>.</returns>
    public static DomainError Problem(string code, string description, string? invalidField = null) =>
        new(code, description, ErrorType.Problem, invalidField);

    /// <summary>
    /// Создаёт ошибку внутреннего сбоя.
    /// </summary>
    /// <param name="code">Устойчивый код для программной обработки.</param>
    /// <param name="description">Описание для клиента.</param>
    /// <param name="invalidField">Поле с ошибкой либо <c>null</c> для ошибки операции.</param>
    /// <returns>Ошибка категории <see cref="ErrorType.Failure"/>.</returns>
    public static DomainError Failure(string code, string description, string? invalidField = null) =>
        new(code, description, ErrorType.Failure, invalidField);

    private const string Delimiter = "||";

    private static string TypeName(ErrorType type) => type switch
    {
        ErrorType.Validation => "VALIDATION",
        ErrorType.NotFound => "NOT_FOUND",
        ErrorType.Conflict => "CONFLICT",
        ErrorType.Forbidden => "FORBIDDEN",
        ErrorType.Unauthorized => "UNAUTHORIZED",
        ErrorType.Problem => "PROBLEM",
        ErrorType.Failure => "FAILURE",
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    private static ErrorType ParseType(string type) => type switch
    {
        "VALIDATION" => ErrorType.Validation,
        "NOT_FOUND" => ErrorType.NotFound,
        "CONFLICT" => ErrorType.Conflict,
        "FORBIDDEN" => ErrorType.Forbidden,
        "UNAUTHORIZED" => ErrorType.Unauthorized,
        "PROBLEM" => ErrorType.Problem,
        "FAILURE" => ErrorType.Failure,
        _ => throw new FormatException("Invalid error type")
    };

    /// <summary>
    /// Кодирует поля ошибки в строку с зарезервированным разделителем.
    /// </summary>
    /// <returns>Поля ошибки, объединённые зарезервированным разделителем.</returns>
    /// <exception cref="FormatException">Код, описание или имя поля содержит зарезервированный разделитель <c>||</c>.</exception>
    public virtual string Serialize()
    {
        string[] parts = [Code, Description, TypeName(Type), InvalidField ?? ""];
        if (parts.Any(part => part.Contains(Delimiter, StringComparison.Ordinal)))
        {
            throw new FormatException("Error field contains reserved delimiter");
        }

        return string.Join(Delimiter, parts);
    }

    /// <summary>
    /// Восстанавливает доменную ошибку или список ошибок из строкового представления.
    /// </summary>
    /// <param name="raw">Строковое представление доменной ошибки.</param>
    /// <returns>Одиночная ошибка или список ошибок в зависимости от входного формата.</returns>
    /// <exception cref="FormatException">Строковый формат или категория ошибки некорректны либо список ошибок пуст.</exception>
    public static DomainError Deserialize(string raw)
    {
        if (raw.StartsWith('{'))
        {
            using var document = JsonDocument.Parse(raw);
            var children = document.RootElement.GetProperty("errors").EnumerateArray().Select(item =>
                new DomainError(item.GetProperty("code").GetString()!, item.GetProperty("description").GetString()!,
                    ParseType(item.GetProperty("type").GetString()!),
                    item.TryGetProperty("invalid_field", out var field) && field.ValueKind != JsonValueKind.Null
                        ? field.GetString()
                        : null)).ToArray();
            if (children.Length == 0)
            {
                throw new FormatException("Error list must not be empty");
            }

            return new DomainErrorList(children);
        }

        var parts = raw.Split(Delimiter);
        if (parts.Length != 4)
        {
            throw new FormatException("Invalid error format");
        }

        return new(parts[0], parts[1], ParseType(parts[2]), parts[3].Length == 0 ? null : parts[3]);
    }

    internal object ToJson() => new Dictionary<string, object?>
    {
        ["code"] = Code,
        ["description"] = Description,
        ["type"] = TypeName(Type),
        ["invalid_field"] = InvalidField
    };
}
