using Npgsql;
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

        var bothRecorded = await unit.RecordDeactivationPhaseAsync(userId, operationId, keycloakLease, cancellationToken);
        if (!bothRecorded.HasValue)
        {
            return false;
        }

        if (bothRecorded.Value)
        {
            if (!user.ConfirmDeactivation(operationId))
            {
                throw new InvalidOperationException("The pending deactivation changed under its lock.");
            }

            await unit.Users.SaveAsync(user, cancellationToken);
        }

        await unit.CommitAsync(cancellationToken);
        return true;
    }
}
