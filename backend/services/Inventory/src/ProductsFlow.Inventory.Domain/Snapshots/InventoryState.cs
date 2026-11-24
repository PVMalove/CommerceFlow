namespace ProductsFlow.Inventory.Domain.Snapshots;

/// <summary>
/// Снимок остатка для восстановления без повторного выполнения операций.
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Quantity">Количество единиц товара.</param>
/// <param name="Reserved">Количество единиц, недоступных для нового резервирования.</param>
public sealed record InventoryState(Guid ProductId, int Quantity, int Reserved);
