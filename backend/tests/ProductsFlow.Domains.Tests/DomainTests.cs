using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Domain.Services;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Identity.Domain.Aggregates;
using ProductsFlow.Identity.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Payment.Domain.Aggregates;
using ProductsFlow.Payment.Domain.Enums;
using ProductsFlow.Payment.Domain.ValueObjects;
using ProductsFlow.Support.Domain.Aggregates;
using ProductsFlow.Support.Domain.ValueObjects;

namespace ProductsFlow.Domains.Tests;

/// <summary>
/// Проверки доменных правил и контрактов: Domain.
/// </summary>
public class DomainTests
{
    private static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-11-22T00:00:00Z");

    /// <summary>
    /// Проверяет необратимость удаления пользователя и удаление исходных учётных данных.
    /// </summary>
    [Fact]
    public void DeletedUserCannotReactivateAndContainsNoOriginalCredentials()
    {
        var user = User.Register(Email.Create("test@example.com").Value, "hash");
        user.Delete();
        Assert.True(user.IsDeleted);
        Assert.False(user.IsActive);
        Assert.DoesNotContain("test@example.com", user.Email.Value);
        Assert.Equal("!deleted-account!", user.PasswordHash);
        Assert.Equal("user_deleted", user.Activate().Error.Code);
        Assert.Equal("user_deleted", user.RequestReactivation().Error.Code);
        Assert.Empty(User.Reconstitute(user.Snapshot()).Events);
    }

    /// <summary>
    /// Проверяет согласованную реактивацию пользователя: ожидание Keycloak, взаимное исключение переходов и публикацию события после подтверждения.
    /// </summary>
    [Fact]
    public void CoordinatedReactivationGuardsTransitionsAndEmitsActivatedEventOnConfirmation()
    {
        var user = User.Register(Email.Create("reactivate@example.com").Value, "hash");
        user.PullEvents();
        Assert.Equal("already_active", user.RequestReactivation().Error.Code);

        Assert.True(user.Deactivate().IsSuccess);
        var deactivationId = user.PendingDeactivationId!.Value;
        Assert.Equal("deactivation_pending", user.RequestReactivation().Error.Code);
        Assert.True(user.ConfirmDeactivation(deactivationId));
        user.PullEvents();

        Assert.True(user.RequestReactivation().IsSuccess);
        var reactivationId = user.PendingReactivationId!.Value;
        Assert.False(user.IsActive);
        Assert.Empty(user.Events);
        Assert.True(user.RequestReactivation().IsSuccess);
        Assert.Equal(reactivationId, user.PendingReactivationId);
        Assert.Equal(reactivationId, User.Reconstitute(user.Snapshot()).PendingReactivationId);

        Assert.Equal("reactivation_pending", user.Deactivate().Error.Code);
        Assert.Equal("reactivation_pending", user.Activate().Error.Code);
        Assert.Equal("reactivation_pending", user.Delete().Error.Code);
        Assert.Equal("user_deactivated", user.ChangePassword("new-hash").Error.Code);
        Assert.False(user.ConfirmReactivation(Guid.NewGuid()));
        Assert.False(user.IsActive);

        Assert.True(user.ConfirmReactivation(reactivationId));
        Assert.True(user.IsActive);
        Assert.Null(user.PendingReactivationId);
        var activated = Assert.Single(user.Events);
        Assert.Equal("user.activated.v1", activated.EventType);
        Assert.Equal(reactivationId, activated.OperationId);
    }

    /// <summary>
    /// Проверяет возврат всех нарушений правил пароля.
    /// </summary>
    [Fact]
    public void PasswordReportsAllFailedRules()
    {
        var result = RawPassword.Create("ABC");
        var errors = Assert.IsType<DomainErrorList>(result.Error).Errors;
        Assert.Equal(new[] { "password_too_short", "password_missing_lowercase", "password_missing_digit" },
            errors.Select(error => error.Code));
    }

    /// <summary>
    /// Проверяет различие доменных политик видимости товара и доступности для оформления.
    /// </summary>
    [Fact]
    public void CatalogVisibilityAndCheckoutEligibilityAreDifferent()
    {
        var visibilityPolicy = new ProductVisibilityPolicy();
        var eligibilityPolicy = new CheckoutEligibilityPolicy();

        var owner = OwnerId.Create(Guid.NewGuid()).Value;
        var stranger = OwnerId.Create(Guid.NewGuid()).Value;
        var product = Product.Create(Guid.NewGuid(), "Phone", "text", 1m, "Phones", owner.Value, BaseTime).Value;

        Assert.True(product.Deactivate(BaseTime.AddMinutes(1)).IsSuccess);
        Assert.True(visibilityPolicy.IsVisible(product, new Viewer(owner, false)));
        Assert.False(visibilityPolicy.IsVisible(product, new Viewer(stranger, false)));

        Assert.Equal("checkout_quote_inactive", eligibilityPolicy.Evaluate(product, ownerIsActive: true).Error.Code);
        Assert.Equal("checkout_quote_hidden", eligibilityPolicy.Evaluate(product, ownerIsActive: false).Error.Code);

        Assert.True(product.MarkDeleted(BaseTime.AddMinutes(2)).IsSuccess);
        Assert.Equal(3, product.SearchRevision.Value);
        Assert.Null(product.Events[^1].Snapshot);
    }

    /// <summary>
    /// Проверяет повторное открытие по ответу автора и идемпотентное обезличивание.
    /// </summary>
    [Fact]
    public void ResolvedTicketReopensOnOwnerReplyAndPrivacyDeletionIsIdempotent()
    {
        var owner = Guid.NewGuid();
        var ticket = Ticket.Create(owner, " Subject ", " First ").Value;
        ticket.ChangeStatus(TicketStatus.InProgress, "admin");
        ticket.ChangeStatus(TicketStatus.Resolved, "admin");
        ticket.AddMessage(owner, " Reply ", "user");
        Assert.Equal(TicketStatus.InProgress, ticket.Status);
        Assert.True(ticket.AnonymizeDeletedUser(owner));
        Assert.Equal(TicketStatus.Closed, ticket.Status);
        Assert.Null(ticket.AuthorId);
        Assert.All(ticket.Messages, m => Assert.Null(m.AuthorId));
        var count = ticket.Messages.Count;
        Assert.False(ticket.AnonymizeDeletedUser(owner));
        Assert.Equal(count, ticket.Messages.Count);
    }

    /// <summary>
    /// Проверяет запрет нового списания до сверки предыдущего неизвестного результата.
    /// </summary>
    [Fact]
    public void PaymentUnknownCaptureMustBeReconciledBeforeNewCapture()
    {
        var payment = PaymentAuthorization.Create("auth", 100, "test", PspAuthorizeOutcome.Success, BaseTime).Value;
        payment.Capture("capture1", PspCaptureOutcome.Unknown);
        Assert.Equal("capture_pending_reconciliation",
            payment.Capture("capture2", PspCaptureOutcome.Captured).Error.Code);
        payment.ReconcileCapture("capture1", PspCaptureLookupOutcome.NotFound);
        payment.Capture("capture2", PspCaptureOutcome.Captured);
        payment.Capture("capture2", PspCaptureOutcome.Captured);
        Assert.Equal(PaymentAuthorizationStatus.Captured, payment.Status);
    }
}
