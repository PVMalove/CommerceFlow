namespace ProductsFlow.Observability.Abstractions;

/// <summary>
/// Проверка токена для извлечения подтверждённого субъекта запроса.
/// </summary>
public interface ITokenVerifier
{
    /// <summary>
    /// Проверяет токен и возвращает идентификатор подтверждённого субъекта.
    /// </summary>
    /// <param name="token">Токен, передаваемый проверяющему адаптеру; значение не журналируется.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Идентификатор подтверждённого субъекта; <c>null</c>, если проверка не подтвердила субъект.</returns>
    Task<string?> VerifySubjectAsync(string token, CancellationToken cancellationToken = default);
}
