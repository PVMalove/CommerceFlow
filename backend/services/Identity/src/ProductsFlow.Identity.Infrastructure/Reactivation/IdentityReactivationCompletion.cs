using Npgsql;
using ProductsFlow.Identity.Infrastructure.Transactions;

namespace ProductsFlow.Identity.Infrastructure.Reactivation;

internal static class IdentityReactivationCompletion
{
    internal static async Task<bool> RecordAsync(NpgsqlDataSource source, Guid userId, Guid operationId,
        Guid keycloakLease, CancellationToken cancellationToken)
    {
        await using var unit =
            await PostgresIdentityUnitOfWork.BeginAsync(source, cancellationToken: cancellationToken);
        var user = await unit.Users.GetForUpdateAsync(userId, cancellationToken);
        if (user?.PendingReactivationId != operationId)
        {
            return false;
        }

        if (!await unit.RecordReactivationPhaseAsync(userId, operationId, keycloakLease, cancellationToken))
        {
            return false;
        }

        if (!user.ConfirmReactivation(operationId))
        {
            throw new InvalidOperationException("The pending reactivation changed under its lock.");
        }

        await unit.Users.SaveAsync(user, cancellationToken);
        await unit.CommitAsync(cancellationToken);
        return true;
    }
}
