using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Order.Domain.Entities;

/// <summary>
/// Неизменяемая строка заказа с ценой в копейках.
/// </summary>
public sealed record OrderLine
{
    private OrderLine(Guid id, Guid productId, int quantity, long unitPriceKopecks)
    {
        Id = id;
        ProductId = productId;
        Quantity = quantity;
        UnitPriceKopecks = unitPriceKopecks;
    }

    /// <summary>
    /// Идентификатор строки.
    /// </summary>
    public Guid Id
    {
        get;
    }

    /// <summary>
    /// Идентификатор товара.
    /// </summary>
    public Guid ProductId
    {
        get;
    }

    /// <summary>
    /// Количество единиц товара; положительное значение.
    /// </summary>
    public int Quantity
    {
        get;
    }

    /// <summary>
    /// Цена единицы товара в копейках; неотрицательное значение.
    /// </summary>
    public long UnitPriceKopecks
    {
        get;
    }

    /// <summary>
    /// Создаёт строку с проверкой идентификаторов и количества.
    /// </summary>
    /// <param name="id">Идентификатор строки.</param>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="quantity">Количество единиц товара; положительное значение.</param>
    /// <param name="unitPriceKopecks">Цена единицы товара в копейках; неотрицательное значение.</param>
    /// <returns>Корректная строка либо ошибка валидации.</returns>
    public static Result<OrderLine, DomainError> Create(Guid id, Guid productId, int quantity, long unitPriceKopecks)
    {
        if (id == Guid.Empty || productId == Guid.Empty || quantity <= 0 || unitPriceKopecks < 0)
        {
            return Result.Failure<OrderLine, DomainError>(OrderLineErrors.InvalidLine());
        }

        return new OrderLine(id, productId, quantity, unitPriceKopecks);
    }
}
