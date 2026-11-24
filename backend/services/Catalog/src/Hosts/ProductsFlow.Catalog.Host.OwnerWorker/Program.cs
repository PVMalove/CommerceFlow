using ProductsFlow.Catalog.Worker;

var builder = Host.CreateApplicationBuilder(args);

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
