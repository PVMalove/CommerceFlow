using CSharpFunctionalExtensions;
using Npgsql;
using ProductsFlow.Identity.Infrastructure.Observability;
using ProductsFlow.Identity.Infrastructure.Transactions;
using ProductsFlow.Identity.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Infrastructure.Deactivation;

/// <summary>Запускает деактивацию владельца из административного контура Identity.</summary>
public sealed class IdentityDeactivationService(NpgsqlDataSource dataSource)
{
    /// <summary>
    /// Принимает идентификатор подтверждённого инициатора, проверяет активного администратора и возвращает операцию после коммита.
    /// </summary>
    public async Task<Result<Guid, DomainError>> RequestAsync(
        Guid userId, Guid actorId, CancellationToken cancellationToken = default)
    {
        if (actorId == userId)
        {
            return Result.Failure<Guid, DomainError>(DomainError.Forbidden(
                "cannot_deactivate_self", "Администратор не может деактивировать свою учётную запись"));
        }

        await using var unit = await PostgresIdentityUnitOfWork.BeginAsync(dataSource, actorId,
            cancellationToken: cancellationToken);
        var actorFirst = actorId.CompareTo(userId) < 0;
        var first = await unit.Users.GetForUpdateAsync(actorFirst ? actorId : userId, cancellationToken);
        var second = await unit.Users.GetForUpdateAsync(actorFirst ? userId : actorId, cancellationToken);
        var actor = actorFirst ? first : second;
        if (actor is not { IsActive: true, Role: Role.Admin })
        {
            return Result.Failure<Guid, DomainError>(DomainError.Forbidden(
                "identity_admin_required", "Требуется активный администратор"));
        }

        var user = actorFirst ? second : first;
        if (user is null)
        {
            return Result.Failure<Guid, DomainError>(DomainError.NotFound("user_not_found", "Пользователь не найден"));
        }

        if (user.PendingDeactivationId is { } pending)
        {
            IdentityLifecycleTelemetry.RecordDeactivationRequest(idempotent: true);
            return Result.Success<Guid, DomainError>(pending);
        }

        var result = user.Deactivate();
        if (result.IsFailure)
        {
            return Result.Failure<Guid, DomainError>(result.Error);
        }

        await unit.Users.SaveAsync(user, cancellationToken);
        await unit.CommitAsync(cancellationToken);
        IdentityLifecycleTelemetry.RecordDeactivationRequest(idempotent: false);
        return Result.Success<Guid, DomainError>(user.PendingDeactivationId!.Value);
    }
}
