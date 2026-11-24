using CSharpFunctionalExtensions;
using ProductsFlow.Catalog.Domain.Errors;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Catalog.Domain.ValueObjects;

/// <summary>
/// Монотонная ревизия документа товара для external versioning в OpenSearch (начинается с 1).
/// </summary>
public readonly record struct SearchRevision : IComparable<SearchRevision>
{
    /// <summary>
    /// Минимально допустимое значение поисковой ревизии.
    /// </summary>
    public const int MinValue = 1;

    /// <summary>
    /// Исходная поисковая ревизия для нового товара.
    /// </summary>
    public static readonly SearchRevision Initial = new(MinValue);

    private SearchRevision(int value)
    {
        Value = value;
    }

    /// <summary>
    /// Положительное целое значение поисковой ревизии.
    /// </summary>
    public int Value
    {
        get;
    }

    /// <summary>
    /// Создаёт поисковую ревизию с проверкой, что значение не меньше <see cref="MinValue"/>.
    /// </summary>
    /// <param name="value">Положительное значение ревизии.</param>
    /// <returns>Валидная <see cref="SearchRevision"/> либо ошибка <c>invalid_search_revision</c>.</returns>
    public static Result<SearchRevision, DomainError> Create(int value)
    {
        if (value < MinValue)
        {
            return Result.Failure<SearchRevision, DomainError>(ProductErrors.InvalidSearchRevision());
        }

        return Result.Success<SearchRevision, DomainError>(new SearchRevision(value));
    }

    /// <summary>
    /// Возвращает следующую ревизию с защитой от переполнения <see cref="int.MaxValue"/>.
    /// </summary>
    /// <returns>Новая <see cref="SearchRevision"/> либо ошибка <c>search_revision_overflow</c>.</returns>
    public Result<SearchRevision, DomainError> Next()
    {
        if (Value < MinValue)
        {
            return Result.Failure<SearchRevision, DomainError>(ProductErrors.InvalidSearchRevision());
        }

        if (Value == int.MaxValue)
        {
            return Result.Failure<SearchRevision, DomainError>(ProductErrors.SearchRevisionOverflow());
        }

        return Result.Success<SearchRevision, DomainError>(new SearchRevision(Value + 1));
    }

    /// <inheritdoc/>
    public int CompareTo(SearchRevision other)
    {
        return Value.CompareTo(other.Value);
    }

    /// <inheritdoc/>
    public override string ToString()
    {
        return Value.ToString();
    }
}
