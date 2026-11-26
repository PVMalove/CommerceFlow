using ProductsFlow.Identity.Domain.Aggregates;
using ProductsFlow.Identity.Domain.DomainEvents;
using ProductsFlow.Identity.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Domain.Primitives;

namespace ProductsFlow.Identity.Domain.Tests;

/// <summary>Unit-тесты агрегата <see cref="User"/>, Value Objects и Smart Enum <see cref="UserEventType"/>.</summary>
public sealed class IdentityDomainTests
{
    private static readonly DateTimeOffset FixedUtc = DateTimeOffset.Parse("2026-11-26T12:00:00Z");

    /// <summary>Проверяет регистрацию, смену пароля, роли, двухфазную деактивацию, реактивацию и удаление пользователя.</summary>
    [Fact]
    public void UserLifecycleEnforcesInvariantsAndProducesDeterministicEvents()
    {
        var email = Email.Create("alice@example.test").Value;
        var user = User.Register(email, "hash-1", FixedUtc);

        Assert.True(user.IsActive);
        Assert.False(user.IsDeleted);
        Assert.Equal(Role.User, user.Role);
        var registered = Assert.Single(user.PullEvents());
        Assert.Equal(UserEventType.Registered.Name, registered.EventType);
        Assert.Equal(FixedUtc, registered.OccurredOnUtc);
        Assert.Equal("alice@example.test", registered.ToPayload()["email"]);

        Assert.True(user.ChangePassword("hash-2", FixedUtc.AddMinutes(1)).IsSuccess);
        Assert.Equal(UserEventType.PasswordChanged.Name, Assert.Single(user.PullEvents()).EventType);

        Assert.True(user.ChangeRole(Role.Admin, FixedUtc.AddMinutes(2)).IsSuccess);
        var roleEvent = Assert.Single(user.PullEvents());
        Assert.Equal(UserEventType.RoleChanged.Name, roleEvent.EventType);
        Assert.Equal("admin", roleEvent.ToPayload()["role"]);
        Assert.Equal("role_unchanged", user.ChangeRole(Role.Admin).Error.Code);

        Assert.True(user.Deactivate(FixedUtc.AddMinutes(3)).IsSuccess);
        Assert.False(user.IsActive);
        Assert.NotNull(user.PendingDeactivationId);
        var deactId = user.PendingDeactivationId!.Value;
        var deactReqEvent = Assert.Single(user.PullEvents());
        Assert.Equal(UserEventType.DeactivationRequested.Name, deactReqEvent.EventType);
        Assert.Equal(deactId, deactReqEvent.OperationId);
        Assert.Equal("deactivation_pending", user.RequestReactivation().Error.Code);
        Assert.Equal("deactivation_pending", user.Delete().Error.Code);

        // Idempotent second deactivate while pending
        Assert.True(user.Deactivate().IsSuccess);
        Assert.Empty(user.Events);

        Assert.False(user.ConfirmDeactivation(Guid.NewGuid()));
        Assert.True(user.ConfirmDeactivation(deactId, FixedUtc.AddMinutes(4)));
        Assert.Null(user.PendingDeactivationId);
        Assert.Equal(UserEventType.Deactivated.Name, Assert.Single(user.PullEvents()).EventType);

        // Coordinated reactivation
        Assert.True(user.RequestReactivation().IsSuccess);
        Assert.False(user.IsActive);
        var reactId = user.PendingReactivationId!.Value;
        Assert.Equal("reactivation_pending", user.Deactivate().Error.Code);
        Assert.True(user.ConfirmReactivation(reactId, FixedUtc.AddMinutes(5)));
        Assert.True(user.IsActive);
        Assert.Null(user.PendingReactivationId);
        Assert.Equal(UserEventType.Activated.Name, Assert.Single(user.PullEvents()).EventType);

        // Delete anonymizes PII
        Assert.True(user.Delete(FixedUtc.AddMinutes(6)).IsSuccess);
        Assert.True(user.IsDeleted);
        Assert.False(user.IsActive);
        Assert.EndsWith("@tombstone.invalid", user.Email.Value, StringComparison.Ordinal);
        Assert.Equal("user_deleted", user.Activate().Error.Code);
        Assert.Equal("already_deleted", user.Delete().Error.Code);
    }

    /// <summary>Проверяет Value Objects: <see cref="Email"/>, <see cref="RawPassword"/>, <see cref="UserId"/>, <see cref="OperationId"/> и <see cref="UserEventType"/>.</summary>
    [Fact]
    public void ValueObjectsAndSmartEnumValidateCorrectly()
    {
        Assert.True(Email.Create("bad-email").IsFailure);
        Assert.Equal("invalid_email", Email.Create("bad-email").Error.Code);

        var badPassword = RawPassword.Create("SHORT");
        Assert.True(badPassword.IsFailure);
        Assert.Equal(ErrorType.Validation, badPassword.Error.Type);

        var okPassword = RawPassword.Create("secret123");
        Assert.True(okPassword.IsSuccess);
        Assert.Equal("[REDACTED]", okPassword.Value.ToString());

        Assert.True(UserId.Create(Guid.Empty).IsFailure);
        var uid = UserId.New();
        Assert.Equal(uid, UserId.Create(uid.Value).Value);

        Assert.True(OperationId.Create(Guid.Empty).IsFailure);
        var oid = OperationId.New();
        Assert.Equal(oid, OperationId.Create(oid.Value).Value);

        Assert.Equal(7, Enumeration.GetAll<UserEventType>().Count);
        Assert.True(Enumeration.TryFromName<UserEventType>("user.deactivation_requested.v1", out var parsed));
        Assert.Equal(UserEventType.DeactivationRequested, parsed);
    }
}
