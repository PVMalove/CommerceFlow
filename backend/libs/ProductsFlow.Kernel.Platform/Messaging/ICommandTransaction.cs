namespace ProductsFlow.Kernel.Platform.Messaging;

// Claim and handler writes must share the same database transaction.
/// <summary>
/// Транзакционная граница inbox и бизнес-изменений команды.
/// </summary>
public interface ICommandTransaction : IAsyncDisposable
{
    /// <summary>
    /// Пытается закрепить идентификатор команды за текущей транзакцией inbox.
    /// </summary>
    /// <param name="command">Конверт команды с ключами корреляции и дедупликации.</param>
    /// <param name="traceContext">Контекст трассировки; <c>null</c> означает его отсутствие.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns><c>true</c> при вставке новой записи; <c>false</c>, если идентификатор уже зарегистрирован.</returns>
    Task<bool> TryClaimAsync(CommandEnvelope command, string? traceContext, CancellationToken cancellationToken);

    /// <summary>
    /// Фиксирует изменения текущей транзакции.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    Task CommitAsync(CancellationToken cancellationToken);
}
