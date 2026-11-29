using ProductsFlow.Storefront.Application.Abstractions;

namespace ProductsFlow.Storefront.Host.Api.Auth;

/// <summary>
/// Проверенный контекст аутентификации клиента BFF на текущем HTTP-запросе.
/// </summary>
/// <param name="Channel">Канал запроса (<see cref="BffChannel.Web"/> или <see cref="BffChannel.Ios"/>).</param>
/// <param name="UserId">Подтверждённый UUID покупателя.</param>
/// <param name="SubjectToken">Действительный токен доступа покупателя для аудитории <c>productsflow-bff</c>.</param>
/// <param name="WebSession">Данные Web-сессии (только для канала <see cref="BffChannel.Web"/>).</param>
public sealed record BffAuthContext(
    BffChannel Channel,
    Guid UserId,
    string SubjectToken,
    BffSessionData? WebSession = null)
{
    /// <summary>
    /// Возвращает безопасное представление без токенов и сессии.
    /// </summary>
    public override string ToString() => $"BffAuthContext {{ Channel = {Channel}, UserId = {UserId:D} }}";
}
