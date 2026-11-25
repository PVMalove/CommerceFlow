using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ProductsFlow.Identity.Host.Worker;

var builder = Host.CreateApplicationBuilder(args);
var database = builder.Configuration.GetConnectionString("Identity")
    ?? throw new InvalidOperationException("ConnectionStrings:Identity is required.");
builder.Services.AddIdentityWorker(database,
    options => builder.Configuration.GetSection("RabbitMq").Bind(options))
    .AddIdentityKeycloakRevocation(options => builder.Configuration.GetSection("Keycloak").Bind(options));
using var host = builder.Build();
await host.RunAsync();
