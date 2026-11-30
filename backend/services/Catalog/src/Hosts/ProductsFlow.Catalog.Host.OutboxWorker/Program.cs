using ProductsFlow.Catalog.OutboxWorker;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Observability.Core;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddProductsFlowObservability(
    builder.Configuration,
    serviceName: "catalog-outbox-worker",
    meterNames: [OutboxMetrics.MeterName],
    activitySourceNames: ["ProductsFlow.Messaging.RabbitMq", "ProductsFlow.Messaging.RabbitMq.Events"]);

var useLegacyPostgres = string.Equals(
    builder.Configuration["CatalogOutbox:PersistenceProvider"],
    "PostgresLegacy",
    StringComparison.OrdinalIgnoreCase);

if (useLegacyPostgres)
{
    var database = builder.Configuration.GetConnectionString("Catalog")
                   ?? throw new InvalidOperationException("ConnectionStrings:Catalog is required.");
    builder.Services.AddCatalogOutboxWorker(
        database,
        options => builder.Configuration.GetSection("RabbitMq").Bind(options));
}
else
{
    builder.Services.AddCatalogSqlServerOutboxWorker(options =>
        builder.Configuration.GetSection("RabbitMq").Bind(options));
}

using var host = builder.Build();
await host.RunAsync();
