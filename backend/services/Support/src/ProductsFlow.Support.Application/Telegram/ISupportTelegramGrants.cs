namespace ProductsFlow.Support.Application.Telegram;

/// <summary>
/// Выдаёт короткоживущий код подтверждённому пользователю для входа через личный чат.
/// </summary>
public interface ISupportTelegramGrants
{
    /// <summary>
    /// Выдаёт код одноразовой привязки к Telegram.
    /// </summary>
    Task<string?> IssueAsync(Guid authorId, CancellationToken cancellationToken);
}
