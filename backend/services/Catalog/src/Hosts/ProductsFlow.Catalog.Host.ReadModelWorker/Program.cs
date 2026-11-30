using Microsoft.Extensions.Hosting;
using ProductsFlow.Catalog.Application.Decorators;
using ProductsFlow.Catalog.Host.ReadModelWorker;
using ProductsFlow.Catalog.ReadModel.Postgres;
using ProductsFlow.Observability.Core;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddProductsFlowObservability(
    builder.Configuration,
    serviceName: "catalog-readmodel-worker",
    meterNames: [CatalogApplicationMetrics.MeterName, CatalogReadModelMetrics.MeterName],
    activitySourceNames: ["ProductsFlow.Messaging.RabbitMq", "ProductsFlow.Messaging.RabbitMq.Events"]);
builder.Services.AddCatalogReadModelWorker();

using var host = builder.Build();
await host.RunAsync();
