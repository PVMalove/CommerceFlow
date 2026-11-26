using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Application.Abstractions;

/// <summary>Порт запуска и чтения долговечных операций согласованной реактивации.</summary>
public interface IIdentityReactivationStore
{
    /// <summary>Запускает согласованную реактивацию пользователя с проверкой активного администратора.</summary>
    /// <param name="userId">Идентификатор целевого пользователя.</param>
    /// <param name="actorId">Идентификатор подтверждённого администратора.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Идентификатор операции реактивации либо доменная ошибка.</returns>
    Task<Result<Guid, DomainError>> RequestReactivationAsync(Guid userId, Guid actorId, CancellationToken cancellationToken = default);

    /// <summary>Читает статус операции реактивации с проверкой активного администратора.</summary>
    /// <param name="actorId">Идентификатор подтверждённого администратора.</param>
    /// <param name="userId">Идентификатор целевого пользователя.</param>
    /// <param name="operationId">Идентификатор операции реактивации.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Модель операции реактивации либо ошибка доступа/поиска.</returns>
    Task<Result<ReactivationOperationView, DomainError>> GetReactivationOperationAsync(
        Guid actorId, Guid userId, Guid operationId, CancellationToken cancellationToken = default);
}
