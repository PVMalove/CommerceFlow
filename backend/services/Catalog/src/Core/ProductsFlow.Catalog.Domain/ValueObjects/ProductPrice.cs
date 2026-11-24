using System.Globalization;
using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Domain.Errors;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.Domain.ValueObjects;

/// <summary>
/// Неотрицательная точная цена товара в рублях на базе 128-битного <see cref="decimal"/> (без float-дрейфа).
/// </summary>
public readonly record struct ProductPrice : IComparable<ProductPrice>
{
    /// <summary>
    /// Множитель перевода рублей в минимальные денежные единицы (копейки).
    /// </summary>
    public const decimal KopecksPerRuble = 100m;

    private ProductPrice(decimal value)
    {
        Value = value;
    }

    /// <summary>
    /// Точное десятичное значение цены в рублях.
    /// </summary>
    public decimal Value
    {
        get;
    }

    /// <summary>
    /// Создаёт цену товара из <see cref="decimal"/> с проверкой неотрицательности.
    /// </summary>
    /// <param name="value">Неотрицательная цена в рублях.</param>
    /// <returns>Валидный <see cref="ProductPrice"/> либо ошибка <c>invalid_price</c>.</returns>
    public static Result<ProductPrice, DomainError> Create(decimal value)
    {
        if (value < 0m)
        {
            return Result.Failure<ProductPrice, DomainError>(ProductErrors.InvalidPrice());
        }

        return Result.Success<ProductPrice, DomainError>(new ProductPrice(value));
    }

    /// <summary>
    /// Преобразует конечное значение <see cref="double"/> (из внешнего JSON/legacy-слоя) в точную цену <see cref="ProductPrice"/>.
    /// </summary>
    /// <param name="value">Конечное неотрицательное число с плавающей запятой.</param>
    /// <returns>Валидный <see cref="ProductPrice"/> либо ошибка <c>invalid_price</c>.</returns>
    public static Result<ProductPrice, DomainError> FromDouble(double value)
    {
        if (!double.IsFinite(value) || value < 0d)
        {
            return Result.Failure<ProductPrice, DomainError>(ProductErrors.InvalidPrice());
        }

        try
        {
            var parsed = decimal.Parse(
                value.ToString("R", CultureInfo.InvariantCulture),
                NumberStyles.Float,
                CultureInfo.InvariantCulture);
            return Create(parsed);
        }
        catch (OverflowException)
        {
            return Result.Failure<ProductPrice, DomainError>(ProductErrors.InvalidPrice());
        }
    }

    /// <summary>
    /// Переводит цену в целые копейки по правилу <c>ROUND_HALF_UP</c> (<see cref="MidpointRounding.AwayFromZero"/>).
    /// </summary>
    /// <returns>Цена в целых копейках либо ошибка <c>invalid_price</c> при переполнении <see cref="long"/>.</returns>
    public Result<long, DomainError> ToKopecks()
    {
        try
        {
            var rounded = decimal.Round(Value * KopecksPerRuble, 0, MidpointRounding.AwayFromZero);
            return Result.Success<long, DomainError>(checked((long)rounded));
        }
        catch (OverflowException)
        {
            return Result.Failure<long, DomainError>(ProductErrors.InvalidPrice());
        }
    }

    /// <inheritdoc/>
    public int CompareTo(ProductPrice other)
    {
        return Value.CompareTo(other.Value);
    }

    /// <inheritdoc/>
    public override string ToString()
    {
        return Value.ToString(CultureInfo.InvariantCulture);
    }
}
