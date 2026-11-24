using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Kernel.Platform.Security;

/// <summary>
/// Проверки полномочий участника до выполнения операции.
/// </summary>
public static class ActorAuthorization
{
    /// <summary>
    /// Проверяет роль администратора и возвращает ошибку авторизации или доступа при её отсутствии.
    /// </summary>
    /// <param name="actor">Подтверждённый участник; <c>null</c> означает отсутствие аутентификации.</param>
    /// <returns>Успешное значение либо доменная ошибка.</returns>
    public static CSharpFunctionalExtensions.Result<Actor, DomainError> RequireAdmin(Actor actor) =>
        actor.Role == ActorRole.Admin
            ? CSharpFunctionalExtensions.Result.Success<Actor, DomainError>(actor)
            : CSharpFunctionalExtensions.Result.Failure<Actor, DomainError>(ActorAuthorizationErrors.Forbidden());
}
