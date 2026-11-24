using System.Text.Json.Serialization;

namespace ProductsFlow.Kernel.Platform.Http;

/// <summary>
/// Данные успешного HTTP-ответа и сведения о странице.
/// </summary>
/// <param name="Data">Полезные данные успешного ответа.</param>
/// <param name="Meta">Метаданные ответа; пустой словарь означает отсутствие сведений о странице; <c>null</c> означает отсутствие значения.</param>
/// <typeparam name="T">Тип элементов страницы.</typeparam>
public sealed record ApiResponse<T>(
    [property: JsonPropertyName("data")] T Data,
    [property: JsonPropertyName("meta")] IReadOnlyDictionary<string, object?> Meta)
{
    /// <summary>
    /// Инициализирует конверт успешного ответа без сведений о странице.
    /// </summary>
    /// <param name="data">Данные успешного ответа.</param>
    public ApiResponse(T data) : this(data, new Dictionary<string, object?>())
    {
    }
}
