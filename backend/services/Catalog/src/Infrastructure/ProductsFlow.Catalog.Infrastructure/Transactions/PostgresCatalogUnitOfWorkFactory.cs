using EFCore.PostgresExtensions.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Catalog.Domain.Repositories;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Infrastructure.Persistence;
using ProductsFlow.Kernel.Platform.Outbox;

namespace ProductsFlow.Catalog.Infrastructure.Transactions;

/// <summary>Создаёт scope и транзакцию с единым пулируемым контекстом для всех адаптеров Catalog.</summary>
/// <param name="scopes">Фабрика областей видимости адаптеров.</param>
public sealed class PostgresCatalogUnitOfWorkFactory(IServiceScopeFactory scopes)
    : ICatalogUnitOfWorkFactory, ICatalogTenantStore
{
    /// <inheritdoc />
    public Task<ICatalogUnitOfWork> BeginAsync(
        Guid? actorUserId = null, string? traceContext = null, CancellationToken cancellationToken = default) =>
        BeginCoreAsync(null, actorUserId, traceContext, cancellationToken);

    /// <inheritdoc />
    public Task<ICatalogUnitOfWork> BeginTenantAsync(
        Guid tenantId, Guid? actorUserId, string? traceContext, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty)
        {
            throw new CatalogTenantAccessDeniedException();
        }

        return BeginCoreAsync(tenantId, actorUserId, traceContext, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> IsMemberAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        return await context.TenantMemberships.AnyAsync(
            row => row.TenantId == tenantId && row.UserId == userId, cancellationToken);
    }

    private async Task<ICatalogUnitOfWork> BeginCoreAsync(
        Guid? tenantId, Guid? actorUserId, string? traceContext, CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        try
        {
            var services = scope.ServiceProvider;
            var operation = services.GetRequiredService<CatalogOperationContext>();
            operation.ActorUserId = actorUserId;
            operation.TraceContext = traceContext;

            var context = services.GetRequiredService<CatalogDbContext>();
            var products = services.GetRequiredService<IProductRepository>();
            var owners = services.GetRequiredService<IOwnerReadModel>();
            var audit = services.GetRequiredService<IProductAuditReader>();
            var identityEvents = services.GetRequiredService<IProcessedIdentityEventRepository>();
            context.RequestTenantId = tenantId;
            var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

            if (tenantId is { } tenant && actorUserId is { } actor
                                       && await context.TenantMemberships
                                           .Where(row => row.TenantId == tenant && row.UserId == actor)
                                           .ForUpdate().AsNoTracking().SingleOrDefaultAsync(cancellationToken) is null)
            {
                throw new CatalogTenantAccessDeniedException();
            }

            return new PostgresCatalogUnitOfWork(scope, transaction, products, owners, audit, identityEvents,
                services.GetRequiredService<ITransactionalEventOutbox>(), traceContext);
        }
        catch
        {
            await scope.DisposeAsync();
            throw;
        }
    }
}
