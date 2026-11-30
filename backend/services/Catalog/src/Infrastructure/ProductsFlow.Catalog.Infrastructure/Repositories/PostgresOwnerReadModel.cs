using EFCore.PostgresExtensions.Extensions;
using Microsoft.EntityFrameworkCore;
using ProductsFlow.Catalog.Domain.Repositories;
using ProductsFlow.Catalog.Domain.Specifications;
using ProductsFlow.Catalog.Infrastructure.Persistence;
using ProductsFlow.Catalog.Infrastructure.Persistence.Models;
using ProductsFlow.Persistence.Postgres.EntityFramework;

namespace ProductsFlow.Catalog.Infrastructure.Repositories;

/// <summary>
/// Применяет частичные события владельца с отдельными атомарными версиями полей
/// и предкомпилированным чтением (<c>EF.CompileAsyncQuery</c>).
/// </summary>
/// <param name="context">Контекст текущего unit of work.</param>
public sealed class PostgresOwnerReadModel(CatalogDbContext context) : IOwnerReadModel
{
    private static readonly Func<CatalogDbContext, Guid, CancellationToken, Task<OwnerRow?>>
        GetByUserIdCompiled = EF.CompileAsyncQuery((CatalogDbContext db, Guid userId, CancellationToken _) =>
            db.Owners.AsNoTracking().SingleOrDefault(row => row.UserId == userId));

    /// <inheritdoc />
    public async Task<OwnerSnapshot?> GetAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var row = await GetByUserIdCompiled(context, userId, cancellationToken);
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

        var row = await context.Owners.Where(item => item.UserId == userId)
            .ForUpdate().AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        return ToSnapshot(row);
    }

    private static OwnerSnapshot? ToSnapshot(OwnerRow? row)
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
    /// <exception cref="ArgumentException"><paramref name="userId"/> пуст или оба изменяемых поля отсутствуют.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="outboxId"/> отрицателен.</exception>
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
        if (await PostgresInsert.TryAddAsync(
                context,
                new OwnerRow
                {
                    UserId = userId,
                    Role = role ?? "user",
                    IsActive = isActive ?? false,
                    LastAppliedOutboxId = outboxId,
                    RoleVersion = role is null ? -1 : outboxId,
                    ActivityVersion = isActive.HasValue ? outboxId : -1
                },
                "owner_read_model_pkey",
                cancellationToken))
        {
            return true;
        }

        return await context.Owners.Where(row => row.UserId == userId
                                                 && ((role != null && (row.RoleVersion ?? row.LastAppliedOutboxId) <
                                                         outboxId)
                                                     || (isActive.HasValue &&
                                                         (row.ActivityVersion ?? row.LastAppliedOutboxId) < outboxId)))
            .ExecuteUpdateAsync(setters => setters
                    .SetProperty(row => row.Role,
                        row => role != null && (row.RoleVersion ?? row.LastAppliedOutboxId) < outboxId
                            ? role
                            : row.Role)
                    .SetProperty(row => row.IsActive,
                        row => isActive.HasValue && (row.ActivityVersion ?? row.LastAppliedOutboxId) < outboxId
                            ? isActive.GetValueOrDefault()
                            : row.IsActive)
                    .SetProperty(row => row.RoleVersion,
                        row => role != null && (row.RoleVersion ?? row.LastAppliedOutboxId) < outboxId
                            ? outboxId
                            : row.RoleVersion ?? row.LastAppliedOutboxId)
                    .SetProperty(row => row.ActivityVersion,
                        row => isActive.HasValue && (row.ActivityVersion ?? row.LastAppliedOutboxId) < outboxId
                            ? outboxId
                            : row.ActivityVersion ?? row.LastAppliedOutboxId)
                    .SetProperty(row => row.LastAppliedOutboxId,
                        row => row.LastAppliedOutboxId < outboxId ? outboxId : row.LastAppliedOutboxId),
                cancellationToken) == 1;
    }
}
