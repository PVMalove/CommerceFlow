using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ProductsFlow.Observability.Core;
using ProductsFlow.Order.Host.Migrator;

var (_, hostArgs) = OrderMigratorCommandLine.Parse(args);

var builder = Host.CreateApplicationBuilder(hostArgs);
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(25));
builder.Services.AddProductsFlowObservability(
    builder.Configuration,
    serviceName: "order-migrator");
builder.Services.AddOrderMigrator(builder.Configuration);

using var host = builder.Build();
await host.Services.GetRequiredService<OrderMigrationRunner>().MigrateAsync();
