using System.Globalization;
using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Order.Domain.Errors;

namespace ProductsFlow.Order.Domain.ValueObjects;

/// <summary>
/// Неотрицательная точная денежная сумма в рублях на базе 128-битного <see cref="decimal"/> (без дрейфа плавающей точки),
/// с безопасным переводом в копейки (<see cref="MidpointRounding.AwayFromZero"/>) на границе контрактов и PostgreSQL.
/// </summary>
public readonly record struct Money : IComparable<Money>
{
    /// <summary>
    /// Количество копеек в одном рубле.
    /// </summary>
    public const decimal KopecksPerRuble = 100m;

    /// <summary>
    /// Нулевая денежная сумма (<c>0m</c>).
    /// </summary>
    public static readonly Money Zero = new(0m);

    private Money(decimal value)
    {
        Value = value;
    }

    /// <summary>
    /// Точное десятичное значение денежной суммы в рублях.
    /// </summary>
    public decimal Value
    {
        get;
    }

    /// <summary>
    /// Создаёт неотрицательную денежную сумму в рублях из <see cref="decimal"/>.
    /// </summary>
    /// <param name="amount">Неотрицательная сумма в рублях.</param>
    /// <returns>Валидный <see cref="Money"/> либо ошибка <c>invalid_money</c>.</returns>
    public static Result<Money, DomainError> Create(decimal amount) =>
        amount < 0m
            ? Result.Failure<Money, DomainError>(OrderErrors.InvalidMoney())
            : Result.Success<Money, DomainError>(new Money(amount));

    /// <summary>
    /// Создаёт точную денежную сумму в рублях из целого числа копеек (граница интеграции с контрактами и БД).
    /// </summary>
    /// <param name="kopecks">Неотрицательная сумма в копейках.</param>
    /// <returns>Валидный <see cref="Money"/> либо ошибка <c>invalid_money</c>.</returns>
    public static Result<Money, DomainError> FromKopecks(long kopecks) =>
        kopecks < 0L
            ? Result.Failure<Money, DomainError>(OrderErrors.InvalidMoney())
            : Result.Success<Money, DomainError>(new Money(kopecks / KopecksPerRuble));

    /// <summary>
    /// Переводит денежную сумму в целые копейки по правилу <c>ROUND_HALF_UP</c> (<see cref="MidpointRounding.AwayFromZero"/>).
    /// </summary>
    /// <returns>Сумма в копейках либо ошибка <c>money_overflow</c> / <c>invalid_money</c>.</returns>
    public Result<long, DomainError> ToKopecks()
    {
        if (Value < 0m)
        {
            return Result.Failure<long, DomainError>(OrderErrors.InvalidMoney());
        }

        try
        {
            var rounded = decimal.Round(Value * KopecksPerRuble, 0, MidpointRounding.AwayFromZero);
            return Result.Success<long, DomainError>(checked((long)rounded));
        }
        catch (OverflowException)
        {
            return Result.Failure<long, DomainError>(OrderErrors.MoneyOverflow());
        }
    }

    /// <summary>
    /// Складывает две денежные суммы с защитой от переполнения <see cref="decimal"/>.
    /// </summary>
    /// <param name="other">Прибавляемая сумма.</param>
    /// <returns>Сумма либо ошибка <c>money_overflow</c>.</returns>
    public Result<Money, DomainError> Add(Money other)
    {
        if (Value < 0m || other.Value < 0m)
        {
            return Result.Failure<Money, DomainError>(OrderErrors.InvalidMoney());
        }

        try
        {
            return Result.Success<Money, DomainError>(new Money(checked(Value + other.Value)));
        }
        catch (OverflowException)
        {
            return Result.Failure<Money, DomainError>(OrderErrors.MoneyOverflow());
        }
    }

    /// <summary>
    /// Умножает цену единицы на количество товара с защитой от переполнения <see cref="decimal"/>.
    /// </summary>
    /// <param name="quantity">Положительное количество единиц товара.</param>
    /// <returns>Стоимость строки либо ошибка <c>invalid_line_quantity</c> / <c>money_overflow</c>.</returns>
    public Result<Money, DomainError> Multiply(LineQuantity quantity)
    {
        if (Value < 0m)
        {
            return Result.Failure<Money, DomainError>(OrderErrors.InvalidMoney());
        }

        if (quantity.IsEmpty)
        {
            return Result.Failure<Money, DomainError>(OrderErrors.InvalidLineQuantity());
        }

        try
        {
            return Result.Success<Money, DomainError>(new Money(checked(Value * quantity.Value)));
        }
        catch (OverflowException)
        {
            return Result.Failure<Money, DomainError>(OrderErrors.MoneyOverflow());
        }
    }

    /// <inheritdoc/>
    public int CompareTo(Money other) => Value.CompareTo(other.Value);

    /// <inheritdoc/>
    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
}
