using System.Text.Json.Serialization;

namespace ProductsFlow.Kernel.Platform.Http;

/// <summary>
/// Код, описание и детали ошибки HTTP-ответа.
/// </summary>
/// <param name="Code">Стабильный код ошибки для программной обработки.</param>
/// <param name="Message">Описание ошибки для клиента.</param>
/// <param name="Details">Ошибки отдельных полей; <c>null</c> означает отсутствие детализации.</param>
public sealed record ErrorBody(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")]
    string Message,
    [property: JsonPropertyName("details"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<ErrorDetail>? Details = null);
