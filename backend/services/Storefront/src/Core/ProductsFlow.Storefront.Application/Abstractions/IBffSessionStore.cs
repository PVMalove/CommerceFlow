namespace ProductsFlow.Storefront.Application.Abstractions;

/// <summary>
/// Защищённое серверное хранилище Web-сессий и одноразовых OIDC <c>state</c>-записей (Redis + AES-256-GCM).
/// Сбой хранилища на Web-маршрутах сигнализируется исключением <see cref="InvalidOperationException"/>
/// или результатом <c>503 upstream_unavailable</c> без влияния на iOS-канал.
/// </summary>
public interface IBffSessionStore
{
    /// <summary>Сохраняет одноразовое состояние входа OIDC на короткий TTL.</summary>
    Task<BffOutcome<bool>> SaveOidcStateAsync(BffOidcStateRecord stateRecord, TimeSpan ttl, CancellationToken cancellationToken);

    /// <summary>Атомарно извлекает и удаляет одноразовую запись состояния входа по <c>state</c>.</summary>
    Task<BffOutcome<BffOidcStateRecord?>> ConsumeOidcStateAsync(string state, CancellationToken cancellationToken);

    /// <summary>Сохраняет или обновляет зашифрованную Web-сессию.</summary>
    Task<BffOutcome<bool>> SaveSessionAsync(BffSessionData session, TimeSpan ttl, CancellationToken cancellationToken);

    /// <summary>Читает и расшифровывает Web-сессию по идентификатору из cookie.</summary>
    Task<BffOutcome<BffSessionData?>> GetSessionAsync(string sessionId, CancellationToken cancellationToken);

    /// <summary>Удаляет Web-сессию из хранилища.</summary>
    Task<BffOutcome<bool>> DeleteSessionAsync(string sessionId, CancellationToken cancellationToken);

    /// <summary>Проверяет готовность подключения к хранилищу сессий для <c>/health/ready</c>.</summary>
    Task<bool> IsReadyAsync(CancellationToken cancellationToken);
}
