using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Application.Abstractions;

/// <summary>Порт запуска, пакетной постановки и чтения административных сверок с Keycloak.</summary>
public interface IIdentityKeycloakReconciliationStore
{
    /// <summary>Запускает или возвращает текущую ожидающую сверку для одного пользователя.</summary>
    /// <param name="userId">Идентификатор доменного пользователя.</param>
    /// <param name="actorId">Идентификатор подтверждённого администратора.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Идентификатор сверки либо ошибка.</returns>
    Task<Result<Guid, DomainError>> RequestReconciliationAsync(Guid userId, Guid actorId, CancellationToken cancellationToken = default);

    /// <summary>Ставит в очередь пакетную сверку исторических деактиваций.</summary>
    /// <param name="actorId">Идентификатор подтверждённого администратора.</param>
    /// <param name="limit">Максимальный размер пакета (1..500).</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Результат пакетной постановки либо ошибка.</returns>
    Task<Result<HistoricalReconciliationBatchView, DomainError>> EnqueueHistoricalDeactivationsAsync(
        Guid actorId, int limit, CancellationToken cancellationToken = default);

    /// <summary>Читает статус операции сверки.</summary>
    /// <param name="actorId">Идентификатор подтверждённого администратора.</param>
    /// <param name="userId">Идентификатор доменного пользователя.</param>
    /// <param name="reconciliationId">Идентификатор операции сверки.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Модель операции сверки либо ошибка.</returns>
    Task<Result<KeycloakReconciliationView, DomainError>> GetReconciliationAsync(
        Guid actorId, Guid userId, Guid reconciliationId, CancellationToken cancellationToken = default);
}
