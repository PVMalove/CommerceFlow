namespace ProductsFlow.Identity.Infrastructure.Profile;

/// <summary>
/// Межподовая шина рассылки событий инвалидации кэша профилей <c>/api/v1/users/me</c>
/// между всеми репликами <c>identity-api</c>.
/// </summary>
public interface IIdentityProfileInvalidationPublisher
{
    /// <summary>
    /// Ставит в очередь межподовую рассылку инвалидации кэша для пользователя <paramref name="userId"/>.
    /// Операция неблокирующая и работает в режиме fail-open (ошибки транспорта не срывают основной сценарий).
    /// </summary>
    /// <param name="userId">Идентификатор пользователя, чей профиль изменился.</param>
    void PublishInvalidation(Guid userId);
}
