using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Inventory.Domain.Aggregates;

/// <summary>
/// Ошибки операций складского остатка с устойчивыми кодами для клиентов.
/// </summary>
public static class InventoryErrors
{
    /// <summary>
    /// Возвращает ошибку: Итоговый остаток не может быть отрицательным.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError NegativeStockAdjustment() => DomainError.Conflict("negative_stock_adjustment",
        "Итоговый остаток не может быть отрицательным");

    /// <summary>
    /// Возвращает ошибку: Количество должно быть положительным целым числом.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError InvalidQuantity() => DomainError.Validation("invalid_quantity",
        "Количество должно быть положительным целым числом", "quantity");

    /// <summary>
    /// Возвращает ошибку: Недостаточно доступного остатка для резервирования.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError InsufficientAvailableStock() => DomainError.Conflict("insufficient_available_stock",
        "Недостаточно доступного остатка для резервирования");

    /// <summary>
    /// Возвращает отказ корректировки для отсутствующего остатка товара.
    /// </summary>
    /// <returns>Ошибка отсутствующей записи с кодом исходного Python-контракта.</returns>
    public static DomainError InventoryNotFound()
    {
        return DomainError.NotFound("inventory_not_found", "Остаток товара не найден");
    }
}
