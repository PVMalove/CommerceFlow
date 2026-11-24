namespace ProductsFlow.Catalog.Domain.UnitOfWork;

/// <summary>Членство инициатора отсутствует или было отозвано до начала записи.</summary>
public sealed class CatalogTenantAccessDeniedException() : Exception("Catalog tenant access denied.");
