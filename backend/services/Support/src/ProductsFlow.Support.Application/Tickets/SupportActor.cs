namespace ProductsFlow.Support.Application.Tickets;

/// <summary>
/// Участник, чья учётная запись и полномочия подтверждены Identity.
/// </summary>
/// <param name="Id">Постоянный идентификатор пользователя.</param>
/// <param name="IsOperator">Право просматривать и модерировать чужие обращения.</param>
public sealed record SupportActor(Guid Id, bool IsOperator)
{
    /// <summary>
    /// Возвращает категорию участника для доменного события.
    /// </summary>
    public string Category => IsOperator ? "admin" : "user";
}
