using System.Text.Json.Serialization;

namespace ProductsFlow.Storefront.Application.Errors;

/// <summary>
/// Внутренний объект <c>error</c> публичного конверта ошибок BFF.
/// </summary>
/// <param name="Code">Устойчивый публичный код ошибки в <c>snake_case</c>.</param>
/// <param name="Message">Безопасное сообщение для клиента без утечки внутренних деталей.</param>
/// <param name="Details">Опциональный список нарушений полей запроса.</param>
public sealed record BffErrorBody(
    string Code,
    string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<BffErrorDetail>? Details = null);
