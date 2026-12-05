using ProductsFlow.Payment.Domain.Enums;
using ProductsFlow.Payment.Domain.ValueObjects;

namespace Payment.Persistence.Postgres.Persistence.Models;

internal sealed class PaymentAuthorizationRow
{
    /// <summary>
    /// Идентификатор записи.
    /// </summary>
    public Guid Id
    {
        get;
        set;
    }

    /// <summary>
    /// Ключ исходной операции для защиты от повторного выполнения.
    /// </summary>
    public string IdempotencyKey
    {
        get;
        set;
    } = null!;

    /// <summary>
    /// Сумма авторизации в копейках.
    /// </summary>
    public int Amount
    {
        get;
        set;
    }

    /// <summary>
    /// Токен PSP; значение не предназначено для журналирования.
    /// </summary>
    public string PaymentMethodToken
    {
        get;
        set;
    } = null!;

    /// <summary>
    /// Текущее состояние жизненного цикла.
    /// </summary>
    public PaymentAuthorizationStatus Status
    {
        get;
        set;
    }

    /// <summary>
    /// Ключ выполненной отмены авторизации либо <c>null</c>.
    /// </summary>
    public string? VoidIdempotencyKey
    {
        get;
        set;
    }

    /// <summary>
    /// Ключ последнего списания или ожидающей сверки операции либо <c>null</c>.
    /// </summary>
    public string? CaptureIdempotencyKey
    {
        get;
        set;
    }

    /// <summary>
    /// Время создания записи с часовым поясом.
    /// </summary>
    public DateTimeOffset CreatedAt
    {
        get;
        set;
    }
}
