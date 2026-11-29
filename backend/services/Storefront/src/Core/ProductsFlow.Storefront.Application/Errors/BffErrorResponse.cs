namespace ProductsFlow.Storefront.Application.Errors;

/// <summary>
/// Публичный JSON-конверт ошибки BFF (<c>{"error": {...}}</c>).
/// </summary>
/// <param name="Error">Тело ошибки.</param>
public sealed record BffErrorResponse(BffErrorBody Error);
