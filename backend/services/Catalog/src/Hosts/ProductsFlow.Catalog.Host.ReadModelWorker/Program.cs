using Microsoft.Extensions.Hosting;
using ProductsFlow.Catalog.Host.ReadModelWorker;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddCatalogReadModelWorker();

using var host = builder.Build();
await host.RunAsync();
