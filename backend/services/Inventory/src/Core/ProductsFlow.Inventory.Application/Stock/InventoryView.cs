namespace ProductsFlow.Inventory.Application.Stock;

/// <summary>
/// Представляет публичный результат корректировки без внутренних полей резерва.
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Quantity">Общий остаток в единицах товара.</param>
public sealed record InventoryView(Guid ProductId, int Quantity);
