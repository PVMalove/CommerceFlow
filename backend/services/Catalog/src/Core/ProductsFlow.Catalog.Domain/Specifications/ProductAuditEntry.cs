namespace ProductsFlow.Catalog.Domain.Specifications;

/// <summary>
/// Запись истории изменений, сохраняемая после удаления товара.
/// </summary>
/// <param name="Id">Порядковый номер записи.</param>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="ActorUserId">Инициатор либо <c>null</c> для фоновой операции или старого не-UUID идентификатора.</param>
/// <param name="Action">Имя действия аудита.</param>
/// <param name="Description">Описание изменений.</param>
/// <param name="CreatedAt">Время изменения в UTC.</param>
public sealed record ProductAuditEntry(
    long Id,
    Guid ProductId,
    Guid? ActorUserId,
    string Action,
    string Description,
    DateTimeOffset CreatedAt);
