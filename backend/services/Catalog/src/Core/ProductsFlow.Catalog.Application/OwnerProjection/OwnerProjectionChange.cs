namespace ProductsFlow.Catalog.Application.OwnerProjection;

/// <summary>
/// Проверенное частичное изменение владельца; отсутствующее поле сохраняет известное значение.
/// </summary>
/// <param name="UserId">Непустой идентификатор владельца.</param>
/// <param name="Role">Новая роль либо <c>null</c>.</param>
/// <param name="IsActive">Новая активность либо <c>null</c>.</param>
public sealed record OwnerProjectionChange(Guid UserId, string? Role, bool? IsActive)
{
    /// <summary>Идентификатор операции, для которой требуется подтверждение Catalog.</summary>
    public Guid? DeactivationId
    {
        get;
        init;
    }
}
