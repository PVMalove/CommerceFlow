using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Security.Identity.Abstractions;

/// <summary>
/// Проверяет подлинность access-токена и возвращает только подтверждённый идентификатор субъекта.
/// </summary>
public interface IAccessTokenVerifier
{
    /// <summary>
    /// Проверяет подпись, издателя, срок действия и единственный UUID в <c>sub</c>.
    /// </summary>
    /// <param name="token">JWT вызывающего; не журналируется и не возвращается в ошибке.</param>
    /// <param name="cancellationToken">Токен отмены ожидания или загрузки JWKS.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит UUID либо безопасную ошибку аутентификации.</returns>
    Task<Result<Guid, DomainError>> VerifyAsync(string token, CancellationToken cancellationToken = default);
}
