using Microsoft.Extensions.Hosting;
using ProductsFlow.Identity.Host.OutboxWorker;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddIdentityOutboxWorker(builder.Configuration);
using var host = builder.Build();
await host.RunAsync();
