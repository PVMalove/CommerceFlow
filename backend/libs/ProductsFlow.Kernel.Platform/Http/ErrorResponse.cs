using System.Text.Json.Serialization;

namespace ProductsFlow.Kernel.Platform.Http;

/// <summary>
/// Конверт ошибки HTTP-ответа.
/// </summary>
/// <param name="Error">Тело ошибки HTTP-ответа.</param>
public sealed record ErrorResponse([property: JsonPropertyName("error")] ErrorBody Error);
