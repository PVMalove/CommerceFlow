namespace ProductsFlow.Catalog.Domain.UnitOfWork;

/// <summary>Формирует область данных запроса Catalog и проверяет членство инициатора.</summary>
public interface ICatalogTenantStore
{
    /// <summary>Проверяет членство в выбранном tenant.</summary>
    Task<bool> IsMemberAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);

    /// <summary>Начинает ограниченную tenant транзакцию и блокирует членство инициатора записи.</summary>
    Task<ICatalogUnitOfWork> BeginTenantAsync(Guid tenantId, Guid? actorUserId, string? traceContext,
        CancellationToken cancellationToken);
}
