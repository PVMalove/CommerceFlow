using ProductsFlow.Payment.Domain.Aggregates;
using ProductsFlow.Payment.Domain.Enums;
using ProductsFlow.Payment.Domain.ValueObjects;

namespace ProductsFlow.Domains.Tests;

/// <summary>
/// Проверяет сверку неизвестного результата списания и правила повторных попыток.
/// </summary>
public sealed class PaymentCaptureReconciliationTests
{
    private const string CaptureKey = "capture-001";
    private const string NextCaptureKey = "capture-002";
    private static readonly DateTimeOffset OccurredAtUtc = new(2026, 11, 22, 10, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Проверяет, что неопределённые ответы сохраняют попытку и блокируют новый ключ списания.
    /// </summary>
    [Fact]
    public void UnknownLookupKeepsCapturePendingAndBlocksNewKey()
    {
        var payment = CreatePendingCapture();
        var pending = payment.Snapshot();

        Assert.True(payment.ReconcileCapture(CaptureKey, PspCaptureLookupOutcome.Unknown).IsSuccess);
        Assert.Equal(pending, payment.Snapshot());
        Assert.True(payment.ReconcileCapture(CaptureKey, PspCaptureLookupOutcome.Unknown).IsSuccess);
        Assert.Equal(pending, payment.Snapshot());

        var wrongLookup = payment.ReconcileCapture(NextCaptureKey, PspCaptureLookupOutcome.Captured);
        Assert.True(wrongLookup.IsFailure);
        Assert.Equal("authorization_not_found", wrongLookup.Error.Code);

        var newCapture = payment.Capture(NextCaptureKey, PspCaptureOutcome.Captured);
        Assert.True(newCapture.IsFailure);
        Assert.Equal("capture_pending_reconciliation", newCapture.Error.Code);

        Assert.True(payment.Capture(CaptureKey, PspCaptureOutcome.Captured).IsSuccess);
        Assert.Equal(pending, payment.Snapshot());
    }

    /// <summary>
    /// Проверяет, что позднее подтверждение завершает ту же попытку и блокирует новое списание.
    /// </summary>
    [Fact]
    public void CapturedLookupAfterUnknownCompletesOriginalCapture()
    {
        var payment = CreatePendingCapture();
        Assert.True(payment.ReconcileCapture(CaptureKey, PspCaptureLookupOutcome.Unknown).IsSuccess);

        Assert.True(payment.ReconcileCapture(CaptureKey, PspCaptureLookupOutcome.Captured).IsSuccess);
        Assert.Equal(PaymentAuthorizationStatus.Captured, payment.Status);
        Assert.Equal(CaptureKey, payment.CaptureIdempotencyKey);

        var captured = payment.Snapshot();
        Assert.True(payment.ReconcileCapture(CaptureKey, PspCaptureLookupOutcome.Unknown).IsSuccess);
        var newCapture = payment.Capture(NextCaptureKey, PspCaptureOutcome.Captured);
        Assert.True(newCapture.IsFailure);
        Assert.Equal("invalid_authorization_state", newCapture.Error.Code);
        Assert.Equal(captured, payment.Snapshot());
    }

    /// <summary>
    /// Проверяет, что подтверждённое отсутствие списания разрешает новую попытку с новым ключом.
    /// </summary>
    [Fact]
    public void NotFoundLookupAfterUnknownAllowsCaptureWithNewKey()
    {
        var payment = CreatePendingCapture();
        Assert.True(payment.ReconcileCapture(CaptureKey, PspCaptureLookupOutcome.Unknown).IsSuccess);

        Assert.True(payment.ReconcileCapture(CaptureKey, PspCaptureLookupOutcome.NotFound).IsSuccess);
        Assert.Equal(PaymentAuthorizationStatus.Authorized, payment.Status);
        Assert.Equal(CaptureKey, payment.CaptureIdempotencyKey);

        var authorized = payment.Snapshot();
        Assert.True(payment.Capture(CaptureKey, PspCaptureOutcome.Captured).IsSuccess);
        Assert.Equal(authorized, payment.Snapshot());

        Assert.True(payment.Capture(NextCaptureKey, PspCaptureOutcome.Captured).IsSuccess);
        Assert.Equal(PaymentAuthorizationStatus.Captured, payment.Status);
        Assert.Equal(NextCaptureKey, payment.CaptureIdempotencyKey);
    }

    private static PaymentAuthorization CreatePendingCapture()
    {
        var payment = PaymentAuthorization.Create("auth-key", 125, "test-token", PspAuthorizeOutcome.Success,
            OccurredAtUtc).Value;
        Assert.True(payment.Capture(CaptureKey, PspCaptureOutcome.Unknown).IsSuccess);
        Assert.Equal(PaymentAuthorizationStatus.CaptureUnknown, payment.Status);
        Assert.Equal(CaptureKey, payment.CaptureIdempotencyKey);
        return payment;
    }
}
