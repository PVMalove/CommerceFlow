using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Inventory.Domain.Entities;

/// <summary>
/// Ошибки инвариантов товарной строки.
/// </summary>
public static class ReservationLineErrors
{
    /// <summary>
    /// Возвращает ошибку некорректных идентификаторов, количества или параметров строки.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_reservation_line</c>.</returns>
    public static DomainError InvalidLine() => DomainError.Validation("invalid_reservation_line",
        "Некорректные идентификаторы, количество или параметры строки");
}
