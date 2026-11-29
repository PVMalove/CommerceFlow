namespace ProductsFlow.Storefront.Application.Errors;

/// <summary>
/// Деталь ошибки отдельного поля запроса в публичном контракте BFF.
/// </summary>
/// <param name="Field">Имя поля запроса в <c>snake_case</c>.</param>
/// <param name="Code">Устойчивый код нарушения в <c>snake_case</c>.</param>
/// <param name="Message">Безопасное сообщение для пользователя.</param>
public sealed record BffErrorDetail(string Field, string Code, string Message);
