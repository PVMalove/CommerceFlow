using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Domain.Errors;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.Domain.ValueObjects;

/// <summary>
/// Название товара с доменным инвариантом длины от <see cref="MinLength"/> до <see cref="MaxLength"/> символов.
/// </summary>
public readonly record struct ProductName
{
    /// <summary>
    /// Минимально допустимая длина названия товара.
    /// </summary>
    public const int MinLength = 3;

    /// <summary>
    /// Максимально допустимая длина названия товара.
    /// </summary>
    public const int MaxLength = 100;

    private ProductName(string value)
    {
        Value = value;
    }

    /// <summary>
    /// Проверенное строковое название товара.
    /// </summary>
    public string Value
    {
        get;
    }

    /// <summary>
    /// Создаёт название товара после проверки длины.
    /// </summary>
    /// <param name="value">Исходная строка названия.</param>
    /// <returns>Валидный <see cref="ProductName"/> либо ошибка <c>invalid_name</c>.</returns>
    public static Result<ProductName, DomainError> Create(string? value)
    {
        if (value is null || value.Length is < MinLength or > MaxLength)
        {
            return Result.Failure<ProductName, DomainError>(ProductErrors.InvalidName());
        }

        return Result.Success<ProductName, DomainError>(new ProductName(value));
    }

    /// <inheritdoc/>
    public override string ToString()
    {
        return Value ?? string.Empty;
    }
}
