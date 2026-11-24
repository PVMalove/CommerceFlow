using System.Text.Json.Serialization;

namespace ProductsFlow.Kernel.Platform.Http;

/// <summary>
/// Нарушение валидации отдельного поля запроса.
/// </summary>
/// <param name="Field">Имя поля запроса с ошибкой; <c>null</c> означает отсутствие значения.</param>
/// <param name="Issue">Описание нарушения для указанного поля.</param>
public sealed record ErrorDetail(
    [property: JsonPropertyName("field"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Field,
    [property: JsonPropertyName("issue")] string Issue);
