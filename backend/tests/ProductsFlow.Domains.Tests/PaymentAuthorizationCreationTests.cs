using ProductsFlow.Payment.Domain.Aggregates;
using ProductsFlow.Payment.Domain.Enums;
using ProductsFlow.Payment.Domain.ValueObjects;

namespace ProductsFlow.Domains.Tests;

/// <summary>
/// Проверяет сумму и начальное состояние авторизации платежа.
/// </summary>
public sealed class PaymentAuthorizationCreationTests
{
    private static readonly DateTimeOffset OccurredAtUtc = new(2026, 11, 22, 10, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Проверяет отказ при отсутствии ключа и сохранение исходного состояния авторизации.
    /// </summary>
    /// <param name="key">Отсутствующий, пустой или пробельный ключ операции.</param>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void AuthorizationRejectsMissingIdempotencyKeys(string? key)
    {
        var created = PaymentAuthorization.Create(key!, 125, "test-token", PspAuthorizeOutcome.Success, OccurredAtUtc);
        Assert.Equal("invalid_idempotency_key", created.Error.Code);

        var payment = PaymentAuthorization.Create("auth-key", 125, "test-token", PspAuthorizeOutcome.Success,
            OccurredAtUtc).Value;
        var before = payment.Snapshot();

        Assert.Equal("invalid_idempotency_key", payment.Void(key!).Error.Code);
        Assert.Equal("invalid_idempotency_key", payment.Capture(key!, PspCaptureOutcome.Captured).Error.Code);
        Assert.Equal("invalid_idempotency_key", payment.ReconcileCapture(key!, PspCaptureLookupOutcome.Captured).Error.Code);
        Assert.Equal(before, payment.Snapshot());
    }

    /// <summary>
    /// Проверяет, что сумма сохраняется в целых копейках.
    /// </summary>
    [Fact]
    public void PaymentAmountPreservesKopecks()
    {
        var amount = PaymentAmount.Create(125);

        Assert.True(amount.IsSuccess);
        Assert.Equal(125L, amount.Value.Kopecks);
    }

    /// <summary>
    /// Проверяет доменную ошибку для неположительной суммы.
    /// </summary>
    /// <param name="kopecks">Невалидная сумма в копейках.</param>
    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void PaymentAmountRejectsNonPositiveKopecks(long kopecks)
    {
        var amount = PaymentAmount.Create(kopecks);

        Assert.True(amount.IsFailure);
        Assert.Equal("invalid_amount", amount.Error.Code);
    }

    /// <summary>
    /// Проверяет, что агрегат возвращает ошибку суммы вызывающему коду.
    /// </summary>
    [Fact]
    public void AuthorizationReturnsInvalidAmount()
    {
        var result = PaymentAuthorization.Create("auth-key", 0, "test-token", PspAuthorizeOutcome.Success, OccurredAtUtc);

        Assert.True(result.IsFailure);
        Assert.Equal("invalid_amount", result.Error.Code);
    }

    /// <summary>
    /// Проверяет доменную ошибку, когда время авторизации не задано.
    /// </summary>
    [Fact]
    public void AuthorizationRejectsDefaultTimestamp()
    {
        var result = PaymentAuthorization.Create("auth-key", 125, "test-token", PspAuthorizeOutcome.Success, default);

        Assert.True(result.IsFailure);
        Assert.Equal("invalid_timestamp", result.Error.Code);
    }

    /// <summary>
    /// Проверяет сохранение переданного времени в агрегате, снимке и восстановленной авторизации.
    /// </summary>
    [Fact]
    public void AuthorizationPreservesExplicitTimestampAcrossSnapshotRoundTrip()
    {
        var result = PaymentAuthorization.Create("auth-key", 125, "test-token", PspAuthorizeOutcome.Success, OccurredAtUtc);

        Assert.True(result.IsSuccess);
        Assert.Equal(OccurredAtUtc, result.Value.CreatedAt);
        var snapshot = result.Value.Snapshot();
        Assert.Equal(OccurredAtUtc, snapshot.CreatedAt);
        Assert.Equal(OccurredAtUtc, PaymentAuthorization.Reconstitute(snapshot).CreatedAt);
    }

    /// <summary>
    /// Проверяет перенос суммы и статуса авторизации в снимок.
    /// </summary>
    /// <param name="outcome">Ответ платёжного провайдера.</param>
    /// <param name="expectedStatus">Соответствующий статус агрегата.</param>
    [Theory]
    [InlineData(PspAuthorizeOutcome.Success, PaymentAuthorizationStatus.Authorized)]
    [InlineData(PspAuthorizeOutcome.Decline, PaymentAuthorizationStatus.Declined)]
    [InlineData(PspAuthorizeOutcome.Timeout, PaymentAuthorizationStatus.AuthorizationUnknown)]
    public void AuthorizationSnapshotPreservesAmountAndProviderOutcome(
        PspAuthorizeOutcome outcome,
        PaymentAuthorizationStatus expectedStatus)
    {
        var result = PaymentAuthorization.Create("auth-key", 125, "test-token", outcome, OccurredAtUtc);

        Assert.True(result.IsSuccess);
        Assert.Equal(expectedStatus, result.Value.Status);
        var snapshot = result.Value.Snapshot();
        Assert.Equal(expectedStatus, snapshot.Status);
        Assert.Equal(125L, snapshot.Amount);
    }
}
