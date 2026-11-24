namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Строка прежней схемы проекции без отдельных версий полей.
/// </summary>
/// <param name="UserId">Идентификатор владельца.</param>
/// <param name="Role">Известная роль.</param>
/// <param name="IsActive">Известная активность.</param>
/// <param name="LastAppliedOutboxId">Прежняя общая версия.</param>
internal sealed record LegacyCatalogOwner(Guid UserId, string Role, bool IsActive, long LastAppliedOutboxId);
