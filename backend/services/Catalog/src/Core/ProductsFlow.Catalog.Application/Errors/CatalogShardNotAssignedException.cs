namespace ProductsFlow.Catalog.Application.Errors;

/// <summary>
/// Исключение отсутствия назначения шарда для запрошенного <c>tenant_id</c> в реестре шардирования PostgreSQL Read-Model.
/// Исключает поиск товара по всем шардам и преобразуется в управляемую ошибку клиента.
/// </summary>
/// <param name="tenantId">Идентификатор tenant без назначения в реестре шардов.</param>
/// <param name="registryVersion">Версия реестра маршрутизации шардов.</param>
public sealed class CatalogShardNotAssignedException(Guid tenantId, int registryVersion)
    : Exception($"Tenant '{tenantId}' is not assigned to any Catalog Read-Model shard in registry v{registryVersion}.")
{
    /// <summary>
    /// Идентификатор tenant, отсутствующий в реестре шардов.
    /// </summary>
    public Guid TenantId { get; } = tenantId;

    /// <summary>
    /// Актуальная версия реестра маршрутизации.
    /// </summary>
    public int RegistryVersion { get; } = registryVersion;
}
