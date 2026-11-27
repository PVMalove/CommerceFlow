namespace ProductsFlow.Identity.Application.Abstractions;

/// <summary>
/// Инвалидирует кэшированный профиль пользователя Identity (<c>/api/v1/users/me</c>)
/// немедленно после изменения его статуса (деактивация, реактивация, удаление).
/// </summary>
public interface IIdentityProfileCacheInvalidator
{
    /// <summary>
    /// Удаляет профиль пользователя <paramref name="userId"/> из локального/распределённого кэша.
    /// </summary>
    /// <param name="userId">Идентификатор пользователя.</param>
    void Invalidate(Guid userId);
}
