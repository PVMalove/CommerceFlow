using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Inventory.Domain.Aggregates;

/// <summary>
/// Ошибки операций складского остатка с устойчивыми кодами для клиентов.
/// </summary>
public static class InventoryErrors
{
    /// <summary>
    /// Возвращает ошибку: Итоговый остаток не может быть меньше зарезервированного количества.
    /// </summary>
    /// <returns>Ошибка конфликта с кодом <c>negative_stock_adjustment</c>.</returns>
    public static DomainError NegativeStockAdjustment() => DomainError.Conflict("negative_stock_adjustment",
        "Итоговый остаток не может быть отрицательным");

    /// <summary>
    /// Возвращает ошибку переполнения счётчика остатка (<c>int.MaxValue</c>).
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>quantity_overflow</c>.</returns>
    public static DomainError QuantityOverflow() => DomainError.Validation("quantity_overflow",
        "Итоговый остаток превышает допустимый предел", "delta");

    /// <summary>
    /// Возвращает ошибку некорректного идентификатора товара.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_product_id</c>.</returns>
    public static DomainError InvalidProductId() => DomainError.Validation("invalid_product_id",
        "Идентификатор товара не может быть пустым", "product_id");

    /// <summary>
    /// Возвращает ошибку отрицательного складского количества.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_stock_quantity</c>.</returns>
    public static DomainError InvalidStockQuantity() => DomainError.Validation("invalid_stock_quantity",
        "Остаток товара не может быть отрицательным", "quantity");

    /// <summary>
    /// Возвращает ошибку: Количество должно быть положительным целым числом.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_quantity</c>.</returns>
    public static DomainError InvalidQuantity() => DomainError.Validation("invalid_quantity",
        "Количество должно быть положительным целым числом", "quantity");

    /// <summary>
    /// Возвращает ошибку пустой или слишком длинной причины корректировки.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_adjustment_reason</c>.</returns>
    public static DomainError InvalidAdjustmentReason() => DomainError.Validation("invalid_adjustment_reason",
        "Причина корректировки должна содержать от 1 до 200 символов", "reason");

    /// <summary>
    /// Возвращает ошибку: Недостаточно доступного остатка для резервирования.
    /// </summary>
    /// <returns>Ошибка конфликта с кодом <c>insufficient_available_stock</c>.</returns>
    public static DomainError InsufficientAvailableStock() => DomainError.Conflict("insufficient_available_stock",
        "Недостаточно доступного остатка для резервирования");

    /// <summary>
    /// Возвращает отказ корректировки для отсутствующего остатка товара.
    /// </summary>
    /// <returns>Ошибка отсутствующей записи с кодом <c>inventory_not_found</c>.</returns>
    public static DomainError InventoryNotFound() => DomainError.NotFound("inventory_not_found",
        "Остаток товара не найден");
}
