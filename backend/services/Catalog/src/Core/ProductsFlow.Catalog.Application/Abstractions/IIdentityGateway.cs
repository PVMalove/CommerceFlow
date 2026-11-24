using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.Application.Abstractions;

/// <summary>
/// Граница обращения к Identity; ожидаемые отказы передаются через Result, отмена запроса распространяется вызывающей стороне.
/// </summary>
public interface IIdentityGateway
{
    /// <summary>
    /// Возвращает актуальные полномочия субъекта bearer-токена.
    /// </summary>
    /// <param name="token">Токен вызывающего; не журналируется и не включается в ошибки.</param>
    /// <param name="cancellationToken">Токен отмены внешнего запроса.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит пользователя либо ошибку доступа или недоступности Identity.</returns>
    Task<Result<IdentityUser, DomainError>> FetchCurrentUserAsync(string token,
        CancellationToken cancellationToken = default);
}
