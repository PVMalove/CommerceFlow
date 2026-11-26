using CSharpFunctionalExtensions;
using Npgsql;
using ProductsFlow.Identity.Domain.Aggregates;
using ProductsFlow.Identity.Domain.ValueObjects;
using ProductsFlow.Identity.Infrastructure.Observability;
using ProductsFlow.Identity.Infrastructure.Transactions;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Infrastructure.Reactivation;

/// <summary>Запускает согласованную реактивацию пользователя из административного контура Identity.</summary>
public sealed class IdentityReactivationService(NpgsqlDataSource dataSource)
{
    /// <summary>
    /// Проверяет активного администратора, фиксирует ожидание подтверждения Keycloak и возвращает ID операции.
    /// </summary>
    public async Task<Result<Guid, DomainError>> RequestAsync(
        Guid userId, Guid actorId, CancellationToken cancellationToken = default)
    {
        await using var unit = await PostgresIdentityUnitOfWork.BeginAsync(dataSource, actorId,
            cancellationToken: cancellationToken);
        if (actorId == userId)
        {
            var self = await unit.Users.GetForUpdateAsync(userId, cancellationToken);
            if (self is not { IsActive: true, Role: Role.Admin })
            {
                return Result.Failure<Guid, DomainError>(DomainError.Forbidden(
                    "identity_admin_required", "Требуется активный администратор"));
            }

            return Result.Failure<Guid, DomainError>(UserErrors.AlreadyActive());
        }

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

        if (user.PendingReactivationId is { } pending)
        {
            IdentityLifecycleTelemetry.RecordReactivationRequest(idempotent: true);
            return Result.Success<Guid, DomainError>(pending);
        }

        var result = user.RequestReactivation();
        if (result.IsFailure)
        {
            return Result.Failure<Guid, DomainError>(result.Error);
        }

        await unit.Users.SaveAsync(user, cancellationToken);
        await unit.CommitAsync(cancellationToken);
        IdentityLifecycleTelemetry.RecordReactivationRequest(idempotent: false);
        return Result.Success<Guid, DomainError>(user.PendingReactivationId!.Value);
    }
}
