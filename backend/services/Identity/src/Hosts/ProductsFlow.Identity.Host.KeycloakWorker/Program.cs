using Microsoft.Extensions.Hosting;
using ProductsFlow.Identity.Host.KeycloakWorker;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddIdentityKeycloakWorker(builder.Configuration);
using var host = builder.Build();
await host.RunAsync();
