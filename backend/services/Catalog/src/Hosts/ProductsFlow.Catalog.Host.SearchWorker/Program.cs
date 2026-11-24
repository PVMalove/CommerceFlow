using Microsoft.Extensions.Hosting;
using ProductsFlow.Catalog.Host.SearchWorker;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddCatalogSearchWorker();

using var host = builder.Build();
await host.RunAsync();
