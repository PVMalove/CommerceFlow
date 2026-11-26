using CSharpFunctionalExtensions;
using ProductsFlow.Inventory.Domain.Aggregates;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Inventory.Domain.ValueObjects;

/// <summary>
/// Неотрицательное количество единиц товара на складе или в резерве (<c>readonly record struct</c>).
/// </summary>
public readonly record struct StockQuantity : IComparable<StockQuantity>
{
    /// <summary>
    /// Нулевое количество товара.
    /// </summary>
    public static readonly StockQuantity Zero = new(0);

    /// <summary>
    /// Числовое значение количества единиц (&gt;= 0).
    /// </summary>
    public int Value { get; }

    private StockQuantity(int value) => Value = value;

    /// <summary>
    /// Создаёт <see cref="StockQuantity"/> с проверкой <paramref name="value"/> &gt;= 0.
    /// </summary>
    /// <param name="value">Количество единиц товара.</param>
    /// <returns>Валидное количество либо ошибка валидации.</returns>
    public static Result<StockQuantity, DomainError> Create(int value) =>
        value < 0
            ? Result.Failure<StockQuantity, DomainError>(InventoryErrors.InvalidStockQuantity())
            : Result.Success<StockQuantity, DomainError>(new StockQuantity(value));

    /// <inheritdoc />
    public int CompareTo(StockQuantity other) => Value.CompareTo(other.Value);
}

/// <summary>
/// Строго положительное количество единиц товара для операций резервирования и освобождения (<c>readonly record struct</c>).
/// </summary>
public readonly record struct PositiveQuantity
{
    /// <summary>
    /// Максимально допустимое количество в одной операции.
    /// </summary>
    public const int MaxAllowed = 1_000_000;

    /// <summary>
    /// Положительное количество единиц (1..1_000_000).
    /// </summary>
    public int Value { get; }

    private PositiveQuantity(int value) => Value = value;

    /// <summary>
    /// Создаёт <see cref="PositiveQuantity"/> с проверкой диапазона <c>1..1_000_000</c>.
    /// </summary>
    /// <param name="value">Запрошенное количество единиц.</param>
    /// <returns>Валидное количество либо ошибка <c>invalid_quantity</c>.</returns>
    public static Result<PositiveQuantity, DomainError> Create(int value) =>
        value is <= 0 or > MaxAllowed
            ? Result.Failure<PositiveQuantity, DomainError>(InventoryErrors.InvalidQuantity())
            : Result.Success<PositiveQuantity, DomainError>(new PositiveQuantity(value));
}
