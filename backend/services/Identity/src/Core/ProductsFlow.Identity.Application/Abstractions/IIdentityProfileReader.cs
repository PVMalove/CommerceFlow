using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Application.Abstractions;

/// <summary>Порт чтения минимального профиля текущего пользователя (без email и пароля).</summary>
public interface IIdentityProfileReader
{
    /// <summary>Возвращает минимальный профиль активного или неактивного неудалённого пользователя.</summary>
    /// <param name="userId">Идентификатор пользователя.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Профиль пользователя либо ошибка <c>NotFound</c>.</returns>
    Task<Result<UserProfileView, DomainError>> GetProfileAsync(Guid userId, CancellationToken cancellationToken = default);
}
