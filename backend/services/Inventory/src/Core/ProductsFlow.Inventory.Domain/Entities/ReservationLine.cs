using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Inventory.Domain.ValueObjects;

namespace ProductsFlow.Inventory.Domain.Entities;

/// <summary>
/// Неизменяемая строка резерва с результатом резервирования.
/// </summary>
public sealed record ReservationLine
{
    private ReservationLine(Guid id, Guid productId, int quantity, ReservationLineStatus status)
    {
        Id = id;
        ProductId = productId;
        Quantity = quantity;
        Status = status;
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
    /// Результат резервирования товара.
    /// </summary>
    public ReservationLineStatus Status
    {
        get;
    }

    /// <summary>
    /// Создаёт строку с проверкой идентификаторов и количества.
    /// </summary>
    /// <param name="id">Идентификатор строки.</param>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="quantity">Количество единиц товара; положительное значение.</param>
    /// <param name="status">Результат резервирования товара.</param>
    /// <returns>Корректная строка либо ошибка валидации.</returns>
    public static Result<ReservationLine, DomainError> Create(Guid id, Guid productId, int quantity,
        ReservationLineStatus status)
    {
        if (id == Guid.Empty || productId == Guid.Empty || quantity <= 0 || !Enum.IsDefined(status))
        {
            return Result.Failure<ReservationLine, DomainError>(ReservationLineErrors.InvalidLine());
        }

        return new ReservationLine(id, productId, quantity, status);
    }
}
