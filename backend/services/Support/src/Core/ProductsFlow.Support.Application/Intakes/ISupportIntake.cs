namespace ProductsFlow.Support.Application.Intakes;

/// <summary>
/// Принимает обращения и возвращает их состояние автору.
/// </summary>
public interface ISupportIntake
{
    /// <summary>
    /// Принимает одно сообщение для указанного ключа источника.
    /// </summary>
    Task<SupportIntakeView?> AcceptAsync(Guid authorId, string sourceKey, string subject, string? text,
        Stream? audio, CancellationToken cancellationToken, long? telegramChatId = null);

    /// <summary>
    /// Возвращает состояние принадлежащего автору сообщения.
    /// </summary>
    Task<SupportIntakeView?> ReadAsync(Guid id, Guid authorId, CancellationToken cancellationToken);
}
