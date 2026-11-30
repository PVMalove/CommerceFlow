using Microsoft.EntityFrameworkCore;
using ProductsFlow.Catalog.Domain.Repositories;
using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence.Models;
using ProductsFlow.Persistence.SqlServer.EntityFramework;

namespace ProductsFlow.Catalog.Persistence.SqlServer.Repositories;

/// <summary>
/// Адаптер <see cref="IOwnerReadModel"/> для MS SQL Server с независимыми атомарными версиями роли и активности.
/// </summary>
public sealed class SqlServerOwnerReadModel(CatalogSqlServerDbContext context) : IOwnerReadModel
{
    private static readonly Func<CatalogSqlServerDbContext, Guid, CancellationToken, Task<SqlServerOwnerRow?>>
        GetByIdCompiled = EF.CompileAsyncQuery((CatalogSqlServerDbContext db, Guid userId, CancellationToken _) =>
            db.Owners.AsNoTracking().SingleOrDefault(row => row.UserId == userId));

    /// <inheritdoc />
    public async Task<OwnerSnapshot?> GetAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var row = await GetByIdCompiled(context, userId, cancellationToken);
        return ToSnapshot(row);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<Guid, OwnerSnapshot>> GetBatchAsync(
        IReadOnlyCollection<Guid> userIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userIds);
        if (userIds.Count == 0)
        {
            return new Dictionary<Guid, OwnerSnapshot>();
        }

        var ids = userIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return new Dictionary<Guid, OwnerSnapshot>();
        }

        var rows = await context.Owners.AsNoTracking()
            .Where(row => ids.Contains(row.UserId))
            .ToListAsync(cancellationToken);

        var snapshots = new Dictionary<Guid, OwnerSnapshot>(rows.Count);
        foreach (var row in rows)
        {
            snapshots[row.UserId] = ToSnapshot(row)!;
        }

        return snapshots;
    }

    /// <inheritdoc />
    public async Task<OwnerSnapshot?> LockForWriteAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("The Catalog write barrier requires a transaction.");
        }

        var row = await context.Owners.FromSqlInterpolated($"""
                                                            SELECT user_id, role, is_active, last_applied_outbox_id, role_version, activity_version
                                                            FROM dbo.owner_read_model WITH (UPDLOCK, ROWLOCK)
                                                            WHERE user_id = {userId}
                                                            """).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        return ToSnapshot(row);
    }

    private static OwnerSnapshot? ToSnapshot(SqlServerOwnerRow? row)
    {
        if (row is null)
        {
            return null;
        }

        return new OwnerSnapshot(
            row.UserId,
            row.Role,
            row.IsActive,
            row.LastAppliedOutboxId,
            (row.RoleVersion ?? row.LastAppliedOutboxId) >= 0
            && (row.ActivityVersion ?? row.LastAppliedOutboxId) >= 0);
    }

    /// <inheritdoc />
    public async Task<bool> ApplyAsync(
        Guid userId,
        string? role,
        bool? isActive,
        long outboxId,
        CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty || (role is null && isActive is null))
        {
            throw new ArgumentException("Owner identifier and at least one changed field are required.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(outboxId);

        if (await SqlServerInsert.TryAddAsync(
                context,
                new SqlServerOwnerRow
                {
                    UserId = userId,
                    Role = role ?? "user",
                    IsActive = isActive ?? false,
                    LastAppliedOutboxId = outboxId,
                    RoleVersion = role is null ? -1 : outboxId,
                    ActivityVersion = isActive.HasValue ? outboxId : -1
                },
                "PK_owner_read_model",
                cancellationToken))
        {
            return true;
        }

        return await context.Owners
            .Where(row => row.UserId == userId
                          && ((role != null && (row.RoleVersion ?? row.LastAppliedOutboxId) < outboxId)
                              || (isActive.HasValue && (row.ActivityVersion ?? row.LastAppliedOutboxId) < outboxId)))
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(
                        row => row.Role,
                        row => role != null && (row.RoleVersion ?? row.LastAppliedOutboxId) < outboxId
                            ? role
                            : row.Role)
                    .SetProperty(
                        row => row.IsActive,
                        row => isActive.HasValue && (row.ActivityVersion ?? row.LastAppliedOutboxId) < outboxId
                            ? isActive.GetValueOrDefault()
                            : row.IsActive)
                    .SetProperty(
                        row => row.RoleVersion,
                        row => role != null && (row.RoleVersion ?? row.LastAppliedOutboxId) < outboxId
                            ? outboxId
                            : row.RoleVersion ?? row.LastAppliedOutboxId)
                    .SetProperty(
                        row => row.ActivityVersion,
                        row => isActive.HasValue && (row.ActivityVersion ?? row.LastAppliedOutboxId) < outboxId
                            ? outboxId
                            : row.ActivityVersion ?? row.LastAppliedOutboxId)
                    .SetProperty(
                        row => row.LastAppliedOutboxId,
                        row => row.LastAppliedOutboxId < outboxId ? outboxId : row.LastAppliedOutboxId),
                cancellationToken) == 1;
    }
}
