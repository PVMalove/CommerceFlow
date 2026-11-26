using System.Globalization;
using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Payment.Domain.Errors;

namespace ProductsFlow.Payment.Domain.ValueObjects;

/// <summary>
/// Положительная сумма авторизации платежа в целых копейках.
/// </summary>
public readonly record struct PaymentAmount : IComparable<PaymentAmount>
{
    private PaymentAmount(long value)
    {
        Kopecks =  value;
    }

    /// <summary>
    /// Сумма авторизации в копейках.
    /// </summary>
    public long Kopecks => field;

    /// <summary>
    /// Создаёт сумму авторизации и проверяет, что она строго положительна.
    /// </summary>
    /// <param name="value">Сумма в целых копейках.</param>
    /// <returns>Сумма авторизации либо ошибка <c>invalid_amount</c>.</returns>
    public static Result<PaymentAmount, DomainError> Create(long value)
    {
        return value <= 0m
            ? Result.Failure<PaymentAmount, DomainError>( PaymentErrors.InvalidAmount())
            : Result.Success<PaymentAmount, DomainError>(new PaymentAmount(value));
    }
    
    /// <inheritdoc/>
    public int CompareTo(PaymentAmount other)
    {
        return Kopecks.CompareTo(other.Kopecks);
    }
    
    /// <inheritdoc/>
    public override string ToString()
    {
        return Kopecks.ToString(CultureInfo.InvariantCulture);
    }
}
