using Microsoft.EntityFrameworkCore;
using ProductsFlow.Catalog.Application.Abstractions;
using ProductsFlow.Catalog.Application.Search;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence.Models;
using ProductsFlow.Persistence.SqlServer.EntityFramework;

namespace ProductsFlow.Catalog.Persistence.SqlServer.Repositories;

/// <summary>
/// Хранилище локального состояния активности владельца для поискового воркера в MS SQL Server
/// (<c>dbo.search_owner_state</c>) с пулируемой фабрикой контекстов <see cref="IDbContextFactory{TContext}"/>.
/// </summary>
public sealed class SqlServerOwnerSearchStateStore(IDbContextFactory<CatalogSqlServerDbContext> contextFactory)
    : IOwnerSearchStateStore
{
    /// <inheritdoc />
    public async Task<OwnerSearchState?> GetAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        var row = await context.OwnerSearchStates
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.UserId == userId, cancellationToken);

        return row is null ? null : new OwnerSearchState(row.UserId, row.IsActive, row.LastAppliedOutboxId);
    }

    /// <inheritdoc />
    public async Task<bool> UpsertAsync(OwnerSearchState state, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        if (await SqlServerInsert.TryAddAsync(
                context,
                new SqlServerOwnerSearchStateRow
                {
                    UserId = state.UserId,
                    IsActive = state.IsActive,
                    LastAppliedOutboxId = state.LastAppliedOutboxId
                },
                "PK_search_owner_state",
                cancellationToken))
        {
            await transaction.CommitAsync(cancellationToken);
            return true;
        }

        var updated = await context.OwnerSearchStates
            .Where(row => row.UserId == state.UserId && row.LastAppliedOutboxId < state.LastAppliedOutboxId)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(row => row.IsActive, state.IsActive)
                    .SetProperty(row => row.LastAppliedOutboxId, state.LastAppliedOutboxId),
                cancellationToken) == 1;

        await transaction.CommitAsync(cancellationToken);
        return updated;
    }
}
