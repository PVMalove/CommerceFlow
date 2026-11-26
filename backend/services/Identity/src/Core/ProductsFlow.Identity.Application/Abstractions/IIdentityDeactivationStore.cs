using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Application.Abstractions;

/// <summary>Порт запуска и чтения долговечных операций деактивации.</summary>
public interface IIdentityDeactivationStore
{
    /// <summary>Запускает деактивацию пользователя с проверкой активного администратора.</summary>
    /// <param name="userId">Идентификатор целевого пользователя.</param>
    /// <param name="actorId">Идентификатор подтверждённого администратора.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Идентификатор операции деактивации либо доменная ошибка.</returns>
    Task<Result<Guid, DomainError>> RequestDeactivationAsync(Guid userId, Guid actorId, CancellationToken cancellationToken = default);

    /// <summary>Читает статус операции деактивации с проверкой активного администратора.</summary>
    /// <param name="actorId">Идентификатор подтверждённого администратора.</param>
    /// <param name="userId">Идентификатор целевого пользователя.</param>
    /// <param name="operationId">Идентификатор операции деактивации.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Модель операции деактивации либо ошибка доступа/поиска.</returns>
    Task<Result<DeactivationOperationView, DomainError>> GetDeactivationOperationAsync(
        Guid actorId, Guid userId, Guid operationId, CancellationToken cancellationToken = default);
}
