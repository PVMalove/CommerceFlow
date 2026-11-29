using ProductsFlow.Storefront.Application.Errors;

namespace ProductsFlow.Storefront.Application.Abstractions;

/// <summary>
/// Результат операции BFF без исключений на доменном потоке управления.
/// </summary>
/// <typeparam name="T">Тип успешного результата.</typeparam>
public readonly record struct BffOutcome<T>
{
    private BffOutcome(T? value, BffError? error)
    {
        Value = value;
        Error = error;
    }

    /// <summary>Успешное значение (не <c>null</c> при <see cref="IsSuccess"/> = <c>true</c>).</summary>
    public T? Value { get; }

    /// <summary>Нормализованная ошибка (не <c>null</c> при <see cref="IsFailure"/> = <c>true</c>).</summary>
    public BffError? Error { get; }

    /// <summary>Признак успешного завершения операции.</summary>
    public bool IsSuccess => Error is null;

    /// <summary>Признак ошибки операции.</summary>
    public bool IsFailure => Error is not null;

    /// <summary>Создаёт успешный результат.</summary>
    public static BffOutcome<T> Success(T value) => new(value, null);

    /// <summary>Создаёт результат с ошибкой.</summary>
    public static BffOutcome<T> Failure(BffError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new(default, error);
    }
}
