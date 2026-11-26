using System.Globalization;
using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Order.Domain.Errors;

namespace ProductsFlow.Order.Domain.ValueObjects;

/// <summary>
/// Положительное количество единиц товара в строке корзины или заказа (4 байта на стеке, с защитой от <c>default</c> и переполнения).
/// </summary>
public readonly record struct LineQuantity : IComparable<LineQuantity>
{
    private LineQuantity(int value)
    {
        Value = value;
    }

    /// <summary>
    /// Количество единиц товара (строго больше нуля для валидного экземпляра).
    /// </summary>
    public int Value
    {
        get;
    }

    /// <summary>
    /// Признак неинициализированного либо неположительного значения (<c>default(LineQuantity)</c>).
    /// </summary>
    public bool IsEmpty => Value <= 0;

    /// <summary>
    /// Создаёт валидное количество товара с проверкой строго положительного значения.
    /// </summary>
    /// <param name="value">Количество единиц товара.</param>
    /// <returns>Валидный <see cref="LineQuantity"/> либо ошибка <c>invalid_line_quantity</c>.</returns>
    public static Result<LineQuantity, DomainError> Create(int value) =>
        value <= 0
            ? Result.Failure<LineQuantity, DomainError>(OrderErrors.InvalidLineQuantity())
            : Result.Success<LineQuantity, DomainError>(new LineQuantity(value));

    /// <summary>
    /// Складывает два количества товара с проверкой целочисленного переполнения (<c>checked</c>).
    /// </summary>
    /// <param name="additional">Добавляемое количество единиц товара.</param>
    /// <returns>Суммарное количество либо ошибка <c>line_quantity_overflow</c>.</returns>
    public Result<LineQuantity, DomainError> Add(LineQuantity additional)
    {
        if (IsEmpty || additional.IsEmpty)
        {
            return Result.Failure<LineQuantity, DomainError>(OrderErrors.InvalidLineQuantity());
        }

        try
        {
            return Result.Success<LineQuantity, DomainError>(new LineQuantity(checked(Value + additional.Value)));
        }
        catch (OverflowException)
        {
            return Result.Failure<LineQuantity, DomainError>(OrderErrors.LineQuantityOverflow());
        }
    }

    /// <inheritdoc/>
    public int CompareTo(LineQuantity other) => Value.CompareTo(other.Value);

    /// <inheritdoc/>
    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
}
