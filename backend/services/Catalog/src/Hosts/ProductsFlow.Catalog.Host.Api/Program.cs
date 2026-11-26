using Microsoft.AspNetCore.Server.Kestrel.Core;
using ProductsFlow.Catalog.Api;

var builder = WebApplication.CreateBuilder(args);

// Раздельные порты Kestrel для Kubernetes (без внутреннего TLS / ALPN):
// 8080 — HTTP/1.1 (REST JSON API, MultipartReader streaming, Health Probes),
// 8081 — HTTP/2 cleartext (h2c) для межсервисного gRPC (CatalogQuoteService).
var httpPort = builder.Configuration.GetValue("CatalogApi:HttpPort", 8080);
var grpcPort = builder.Configuration.GetValue("CatalogApi:GrpcPort", 8081);

builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.ListenAnyIP(httpPort, listen => listen.Protocols = HttpProtocols.Http1);
    options.ListenAnyIP(grpcPort, listen => listen.Protocols = HttpProtocols.Http2);
});

var useLegacyPostgres = string.Equals(
    builder.Configuration["CatalogApi:PersistenceProvider"],
    "PostgresLegacy",
    StringComparison.OrdinalIgnoreCase);

if (useLegacyPostgres)
{
    var connectionString = builder.Configuration.GetConnectionString("Catalog")
                           ?? throw new InvalidOperationException("ConnectionStrings:Catalog is required.");
    if (builder.Configuration.GetValue("CatalogApi:AllowLegacyIdentityTokens", false))
    {
        var identityAddress = new Uri(builder.Configuration["Identity:BaseAddress"]
                                      ?? throw new InvalidOperationException("Identity:BaseAddress is required."));
        builder.Services.AddCatalogHttpApi(connectionString, identityAddress,
            options => builder.Configuration.GetSection("Identity:Token").Bind(options));
    }
    else
    {
        builder.Services.AddCatalogKeycloakHttpApi(connectionString, builder.Configuration);
    }
}
else
{
    var enableRedisCache = builder.Configuration.GetValue("CatalogSearch:EnableRedisCache", true);
    builder.Services.AddCatalogApi(builder.Configuration, enableRedisCache);
}

await using var app = builder.Build();
app.MapCatalogApi();
await app.RunAsync();
