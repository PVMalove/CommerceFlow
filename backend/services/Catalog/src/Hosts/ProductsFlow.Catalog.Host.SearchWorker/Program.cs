using Microsoft.Extensions.Hosting;
using ProductsFlow.Catalog.Host.SearchWorker;
using ProductsFlow.Catalog.Search;
using ProductsFlow.Observability.Core;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddProductsFlowObservability(
    builder.Configuration,
    serviceName: "catalog-search-worker",
    meterNames: [CatalogSearchMetrics.MeterName],
    activitySourceNames: ["ProductsFlow.Messaging.RabbitMq", "ProductsFlow.Messaging.RabbitMq.Events"]);
builder.Services.AddCatalogSearchWorker();

using var host = builder.Build();
await host.RunAsync();
