using Microsoft.EntityFrameworkCore;

namespace ProductsFlow.Support.Infrastructure.Persistence;

internal sealed class SupportReadOnlyDbContextFactory
{
    private readonly DbContextOptions<SupportDbContext>? readOnlyOptions;

    public SupportReadOnlyDbContextFactory(DbContextOptions<SupportDbContext>? readOnlyOptions = null)
    {
        this.readOnlyOptions = readOnlyOptions;
    }

    public bool UsesDedicatedReplica => this.readOnlyOptions is not null;

    public SupportDbContext CreateReadOnlyContext()
    {
        if (this.readOnlyOptions is null)
        {
            throw new InvalidOperationException("No dedicated read-replica DbContextOptions configured.");
        }

        return new SupportDbContext(this.readOnlyOptions);
    }
}
