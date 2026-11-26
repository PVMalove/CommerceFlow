using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ProductsFlow.Inventory.Host.SagaWorker;
using ProductsFlow.Inventory.Worker.Persistence;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(25));
builder.Services.AddInventorySagaWorker(builder.Configuration);

using var host = builder.Build();
await using (var scope = host.Services.CreateAsyncScope())
{
    var database = scope.ServiceProvider.GetRequiredService<InventoryInboxDbContext>();
    if ((await database.Database.GetPendingMigrationsAsync()).Any())
    {
        throw new InvalidOperationException(
            "Apply Inventory inbox migrations via ProductsFlow.Inventory.Host.Migrator --migrate before starting SagaWorker.");
    }
}

await host.RunAsync();
