using ProductsFlow.Support.Domain.Enums;

namespace ProductsFlow.Support.Application.Tickets;

/// <summary>
/// Участник, чья учётная запись и полномочия подтверждены Identity.
/// </summary>
/// <param name="Id">Постоянный идентификатор пользователя.</param>
/// <param name="IsOperator">Право просматривать и модерировать чужие обращения.</param>
public sealed record SupportActor(Guid Id, bool IsOperator)
{
    /// <summary>
    /// Возвращает категорию участника для доменного события (<c>admin</c> или <c>user</c>).
    /// </summary>
    public string Category => IsOperator ? SupportActorCategory.Admin : SupportActorCategory.User;
}
