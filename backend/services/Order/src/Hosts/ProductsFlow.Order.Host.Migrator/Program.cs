using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ProductsFlow.Observability.Core;
using ProductsFlow.Order.Host.Migrator;

string[] supportedCommands = ["--migrate"];

var selectedCommands = args
    .Where(argument => supportedCommands.Contains(argument, StringComparer.Ordinal))
    .ToArray();

if (selectedCommands.Length != 1)
{
    throw new ArgumentException("Specify exactly one maintenance command: --migrate.");
}

var hostArgs = args
    .Where(argument => !supportedCommands.Contains(argument, StringComparer.Ordinal))
    .ToArray();

var builder = Host.CreateApplicationBuilder(hostArgs);
builder.Services.AddProductsFlowObservability(
    builder.Configuration,
    serviceName: "order-migrator");
builder.Services.AddOrderMigrator(builder.Configuration);

using var host = builder.Build();
await host.Services.GetRequiredService<OrderMigrationRunner>().MigrateAsync();
