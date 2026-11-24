namespace ProductsFlow.Kernel.Platform.Messaging;

/// <summary>
/// Публикация команд с подтверждением транспорта.
/// </summary>
public interface ICommandPublisher
{
    /// <summary>
    /// Публикует конверт команды и ожидает подтверждение транспорта.
    /// </summary>
    /// <param name="command">Конверт команды с ключами корреляции и дедупликации.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns><c>true</c> после подтверждённой отправки; <c>false</c> при неподтверждённой или немаршрутизируемой публикации.</returns>
    Task<bool> PublishAsync(CommandEnvelope command, CancellationToken cancellationToken = default);
}
