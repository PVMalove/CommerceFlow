using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ProductsFlow.Inventory.Host.ReadModelWorker;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(25));
builder.Services.AddInventoryReadModelWorker(builder.Configuration);

using var host = builder.Build();
await host.RunAsync();
