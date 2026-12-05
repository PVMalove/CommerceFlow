using ProductsFlow.Payment.Domain.Enums;
using ProductsFlow.Payment.Domain.ValueObjects;

namespace ProductsFlow.Payment.Domain.Snapshots;

/// <summary>
/// Снимок авторизации платежа; строковое представление исключает токен PSP.
/// </summary>
/// <param name="Id">Идентификатор записи.</param>
/// <param name="IdempotencyKey">Ключ исходной операции для защиты от повторного выполнения.</param>
/// <param name="Amount">Сумма авторизации в копейках.</param>
/// <param name="PaymentMethodToken">Токен PSP; значение не предназначено для журналирования.</param>
/// <param name="Status">Текущее состояние жизненного цикла.</param>
/// <param name="VoidIdempotencyKey">Ключ выполненной отмены авторизации либо <c>null</c>.</param>
/// <param name="CaptureIdempotencyKey">Ключ последнего списания или ожидающей сверки операции либо <c>null</c>.</param>
/// <param name="CreatedAt">Время создания записи с часовым поясом.</param>
public sealed record PaymentState(
    Guid Id,
    string IdempotencyKey,
    long Amount,
    string PaymentMethodToken,
    PaymentAuthorizationStatus Status,
    string? VoidIdempotencyKey,
    string? CaptureIdempotencyKey,
    DateTimeOffset CreatedAt)
{
    /// <inheritdoc />
    public override string ToString() =>
        $"PaymentState {{ Id = {Id}, Amount = {Amount}, Status = {Status}, CreatedAt = {CreatedAt} }}";
}
