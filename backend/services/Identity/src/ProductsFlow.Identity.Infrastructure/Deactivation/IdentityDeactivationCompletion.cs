using Npgsql;
using ProductsFlow.Identity.Infrastructure.Observability;
using ProductsFlow.Identity.Infrastructure.Transactions;

namespace ProductsFlow.Identity.Infrastructure.Deactivation;

internal static class IdentityDeactivationCompletion
{
    internal static async Task<bool> RecordAsync(NpgsqlDataSource source, Guid userId, Guid operationId,
        Guid? keycloakLease, string? traceContext, CancellationToken cancellationToken)
    {
        await using var unit = await PostgresIdentityUnitOfWork.BeginAsync(source, traceContext: traceContext,
            cancellationToken: cancellationToken);
        var user = await unit.Users.GetForUpdateAsync(userId, cancellationToken);
        if (user?.PendingDeactivationId != operationId)
        {
            return false;
        }

        var phase = await unit.RecordDeactivationPhaseAsync(userId, operationId, keycloakLease, cancellationToken);
        if (!phase.HasValue)
        {
            return false;
        }

        if (phase.Value.BothRecorded)
        {
            if (!user.ConfirmDeactivation(operationId))
            {
                throw new InvalidOperationException("The pending deactivation changed under its lock.");
            }

            await unit.Users.SaveAsync(user, cancellationToken);
        }

        await unit.CommitAsync(cancellationToken);
        IdentityLifecycleTelemetry.RecordDeactivationPhaseDuration(
            keycloakLease.HasValue ? "keycloak_revocation" : "catalog_barrier",
            phase.Value.Elapsed);
        if (phase.Value.BothRecorded)
        {
            IdentityLifecycleTelemetry.RecordDeactivationPhaseDuration("total", phase.Value.Elapsed);
        }

        return true;
    }
}
