using ProductsFlow.Support.Application.Tickets;

namespace ProductsFlow.Support.Application.Identity;

/// <summary>
/// Получает подтверждённую учётную запись и актуальные права текущего клиента.
/// </summary>
public interface ISupportIdentity
{
    /// <summary>
    /// Проверяет подпись токена и состояние пользователя в Identity.
    /// </summary>
    /// <param name="token">Bearer-токен текущего запроса либо <c>null</c>.</param>
    /// <param name="cancellationToken">Токен отмены проверки.</param>
    /// <returns>Задача с подтверждённым участником либо <c>null</c> при отказе в доступе.</returns>
    Task<SupportActor?> ResolveAsync(string? token, CancellationToken cancellationToken);
}
