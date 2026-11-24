using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Inventory.Domain.Aggregates;

/// <summary>
/// Ошибки операций резерва с устойчивыми кодами для клиентов.
/// </summary>
public static class ReservationErrors
{
    /// <summary>
    /// Возвращает ошибку: Резерв не находится в активном состоянии.
    /// </summary>
    /// <returns>Ошибка с устойчивым кодом и категорией.</returns>
    public static DomainError ReservationNotActive() =>
        DomainError.Conflict("reservation_not_active", "Резерв не находится в активном состоянии");
}
