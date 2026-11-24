using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Domain.Errors;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.Domain.ValueObjects;

/// <summary>
/// Категория товара с доменным инвариантом длины от <see cref="MinLength"/> до <see cref="MaxLength"/> символов.
/// </summary>
public readonly record struct ProductCategory
{
    /// <summary>
    /// Минимально допустимая длина категории товара.
    /// </summary>
    public const int MinLength = 3;

    /// <summary>
    /// Максимально допустимая длина категории товара.
    /// </summary>
    public const int MaxLength = 100;

    private ProductCategory(string value)
    {
        Value = value;
    }

    /// <summary>
    /// Проверенная строка категории товара.
    /// </summary>
    public string Value
    {
        get;
    }

    /// <summary>
    /// Создаёт категорию товара после проверки длины.
    /// </summary>
    /// <param name="value">Исходная строка категории.</param>
    /// <returns>Валидная <see cref="ProductCategory"/> либо ошибка <c>invalid_category</c>.</returns>
    public static Result<ProductCategory, DomainError> Create(string? value)
    {
        if (value is null || value.Length is < MinLength or > MaxLength)
        {
            return Result.Failure<ProductCategory, DomainError>(ProductErrors.InvalidCategory());
        }

        return Result.Success<ProductCategory, DomainError>(new ProductCategory(value));
    }

    /// <inheritdoc/>
    public override string ToString()
    {
        return Value ?? string.Empty;
    }
}
