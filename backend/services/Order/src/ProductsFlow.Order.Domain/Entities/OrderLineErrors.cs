using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Order.Domain.Entities;

/// <summary>
/// Ошибки инвариантов товарной строки.
/// </summary>
public static class OrderLineErrors
{
    /// <summary>
    /// Возвращает ошибку некорректных идентификаторов, количества или параметров строки.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_order_line</c>.</returns>
    public static DomainError InvalidLine() => DomainError.Validation("invalid_order_line",
        "Некорректные идентификаторы, количество или параметры строки");
}
