using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ProductsFlow.Inventory.Host.OutboxWorker;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(25));
builder.Services.AddInventoryOutboxWorker(builder.Configuration);

using var host = builder.Build();
await host.RunAsync();
