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
    /// <returns>Ошибка конфликта с кодом <c>reservation_not_active</c>.</returns>
    public static DomainError ReservationNotActive() =>
        DomainError.Conflict("reservation_not_active", "Резерв не находится в активном состоянии");

    /// <summary>
    /// Возвращает ошибку попытки выделения просроченного резерва.
    /// </summary>
    /// <returns>Ошибка конфликта с кодом <c>reservation_expired</c>.</returns>
    public static DomainError ReservationExpired() =>
        DomainError.Conflict("reservation_expired", "Срок действия резерва истёк");

    /// <summary>
    /// Возвращает ошибку некорректного идентификатора заказа.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_order_id</c>.</returns>
    public static DomainError InvalidOrderId() =>
        DomainError.Validation("invalid_order_id", "Идентификатор заказа не может быть пустым", "order_id");

    /// <summary>
    /// Возвращает ошибку некорректного срока действия резерва (TTL).
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_reservation_ttl</c>.</returns>
    public static DomainError InvalidReservationTtl() =>
        DomainError.Validation("invalid_reservation_ttl", "Срок действия резерва должен составлять от 1 до 1440 минут", "ttl_minutes");
}
