using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Order.Domain.Errors;

namespace ProductsFlow.Order.Domain.ValueObjects;

/// <summary>
/// Строго типизированный идентификатор платёжной авторизации (hold) у провайдера PSP.
/// </summary>
public readonly record struct PaymentAuthorizationId : IComparable<PaymentAuthorizationId>, IComparable
{
    private PaymentAuthorizationId(Guid value)
    {
        Value = value;
    }

    /// <summary>
    /// Базовое значение <see cref="Guid"/>.
    /// </summary>
    public Guid Value
    {
        get;
    }

    /// <summary>
    /// Признак неинициализированного пустого идентификатора (<c>default(PaymentAuthorizationId)</c>).
    /// </summary>
    public bool IsEmpty => Value == Guid.Empty;

    /// <summary>
    /// Создаёт идентификатор платёжной авторизации из <see cref="Guid"/> с проверкой на пустое значение.
    /// </summary>
    /// <param name="value">Идентификатор авторизации PSP.</param>
    /// <returns>Валидный <see cref="PaymentAuthorizationId"/> либо ошибка <c>invalid_payment_authorization_id</c>.</returns>
    public static Result<PaymentAuthorizationId, DomainError> Create(Guid value) =>
        value == Guid.Empty
            ? Result.Failure<PaymentAuthorizationId, DomainError>(OrderErrors.InvalidPaymentAuthorizationId())
            : Result.Success<PaymentAuthorizationId, DomainError>(new PaymentAuthorizationId(value));

    /// <inheritdoc/>
    public int CompareTo(PaymentAuthorizationId other) => Value.CompareTo(other.Value);

    /// <inheritdoc/>
    public int CompareTo(object? obj) => obj is PaymentAuthorizationId other ? CompareTo(other) : 1;

    /// <inheritdoc/>
    public override string ToString() => Value.ToString("D");
}
