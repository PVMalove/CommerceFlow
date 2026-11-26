using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ProductsFlow.Inventory.Host.Migrator;

var command = InventoryMigratorCommand.Parse(args);
var builder = Host.CreateApplicationBuilder();
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(25));
builder.Services.AddInventoryMigrator(builder.Configuration);

using var host = builder.Build();
await using var scope = host.Services.CreateAsyncScope();
var runner = scope.ServiceProvider.GetRequiredService<InventoryMigrationRunner>();
await runner.ExecuteAsync(command);
