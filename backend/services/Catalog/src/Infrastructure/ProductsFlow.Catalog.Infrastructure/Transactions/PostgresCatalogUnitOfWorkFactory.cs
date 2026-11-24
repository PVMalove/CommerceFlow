using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Catalog.Domain.Repositories;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using ProductsFlow.Catalog.Infrastructure.Persistence;

namespace ProductsFlow.Catalog.Infrastructure.Transactions;

/// <summary>Создаёт scope и транзакцию с единым пулируемым контекстом для всех адаптеров Catalog.</summary>
/// <param name="scopes">Фабрика областей видимости адаптеров.</param>
public sealed class PostgresCatalogUnitOfWorkFactory(IServiceScopeFactory scopes) : ICatalogUnitOfWorkFactory
{
    /// <inheritdoc />
    public async Task<ICatalogUnitOfWork> BeginAsync(
        Guid? actorUserId = null,
        string? traceContext = null,
        CancellationToken cancellationToken = default)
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
            var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

            return new PostgresCatalogUnitOfWork(scope, transaction, products, owners, audit, identityEvents);
        }
        catch
        {
            await scope.DisposeAsync();
            throw;
        }
    }
}
