using ProductsFlow.Catalog.OutboxWorker;

var builder = Host.CreateApplicationBuilder(args);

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
    builder.Services.AddCatalogSqlServerOutboxWorker(
        options => builder.Configuration.GetSection("RabbitMq").Bind(options));
}

using var host = builder.Build();
await host.RunAsync();
