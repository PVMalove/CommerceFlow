using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Order.Domain.Aggregates;

/// <summary>
/// Ошибки создания и изменения заказа.
/// </summary>
public static class OrderErrors
{
    /// <summary>
    /// Возвращает ошибку нарушения инвариантов нового агрегата.
    /// </summary>
    /// <returns>Ошибка валидации с кодом <c>invalid_order</c>.</returns>
    public static DomainError InvalidOrder() =>
        DomainError.Validation("invalid_order", "Некорректные идентификаторы или состав агрегата");
}
