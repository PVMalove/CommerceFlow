using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ProductsFlow.Support.Infrastructure.Persistence;

internal sealed class SupportDbContextFactory : IDesignTimeDbContextFactory<SupportDbContext>
{
    public SupportDbContextFactory()
    {
    }

    public SupportDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("ConnectionStrings__Support")
                         ?? "Host=localhost;Database=productsflow_support;Username=postgres";
        var options = new DbContextOptionsBuilder<SupportDbContext>()
            .UseNpgsql(connection, postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "support"))
            .Options;
        return new SupportDbContext(options);
    }
}
