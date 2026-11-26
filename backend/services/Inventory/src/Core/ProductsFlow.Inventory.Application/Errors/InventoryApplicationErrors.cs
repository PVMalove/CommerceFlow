using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Inventory.Application.Errors;

/// <summary>
/// Создаёт ожидаемые отказы прикладных операций Inventory.
/// </summary>
public static class InventoryApplicationErrors
{
    /// <summary>
    /// Возвращает отказ команды с отсутствующим покупателем, товаром или причиной корректировки.
    /// </summary>
    /// <returns>Ошибка валидации запроса без открытия транзакции.</returns>
    public static DomainError InvalidAdjustment()
    {
        return DomainError.Validation("invalid_stock_adjustment",
            "Требуются подтверждённый инициатор, товар и причина корректировки");
    }

    /// <summary>
    /// Возвращает отказ некорректного заказа или строки резерва.
    /// </summary>
    /// <returns>Ошибка валидации идентификаторов и положительного количества.</returns>
    public static DomainError InvalidReservationRequest()
    {
        return DomainError.Validation("invalid_reservation_request",
            "Требуются идентификатор заказа и корректные строки резервирования");
    }
}
