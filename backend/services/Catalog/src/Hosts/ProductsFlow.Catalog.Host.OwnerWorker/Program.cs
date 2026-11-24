using ProductsFlow.Catalog.Application.Decorators;
using ProductsFlow.Catalog.Worker;
using ProductsFlow.Observability.Core;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddProductsFlowObservability(
    builder.Configuration,
    serviceName: "catalog-owner-worker",
    meterNames: [CatalogApplicationMetrics.MeterName],
    activitySourceNames: ["ProductsFlow.Messaging.RabbitMq", "ProductsFlow.Messaging.RabbitMq.Events"]);

var useLegacyPostgres = string.Equals(
    builder.Configuration["CatalogWorker:PersistenceProvider"],
    "PostgresLegacy",
    StringComparison.OrdinalIgnoreCase);

if (useLegacyPostgres)
{
    var database = builder.Configuration.GetConnectionString("Catalog")
                   ?? throw new InvalidOperationException("ConnectionStrings:Catalog is required.");
    builder.Services.AddCatalogProjectionWorker(
        database,
        options => builder.Configuration.GetSection("RabbitMq").Bind(options));
}
else
{
    builder.Services.AddCatalogSqlServerOwnerWorker(
        options => builder.Configuration.GetSection("RabbitMq").Bind(options));
}

using var host = builder.Build();
await host.RunAsync();
