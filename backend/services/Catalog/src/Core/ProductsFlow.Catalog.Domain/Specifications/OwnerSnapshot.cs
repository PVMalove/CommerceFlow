namespace ProductsFlow.Catalog.Domain.Specifications;

/// <summary>
/// Локальный снимок владельца, полученный из Identity.
/// </summary>
/// <param name="UserId">Идентификатор владельца.</param>
/// <param name="Role">Последняя известная роль.</param>
/// <param name="IsActive">Последний известный признак активности.</param>
/// <param name="LastAppliedOutboxId">Наибольшая версия применённых изменений полей; <c>0</c> означает синхронный добор.</param>
/// <param name="IsComplete">Признак наличия известных роли и активности; неполный снимок допускает холодный добор неизвестных полей.</param>
public sealed record OwnerSnapshot(
    Guid UserId,
    string Role,
    bool IsActive,
    long LastAppliedOutboxId,
    bool IsComplete = true);
