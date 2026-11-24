using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ProductsFlow.Support.Infrastructure;

var builder = Host.CreateApplicationBuilder(args);
var settings = builder.Configuration;
builder.Services.AddSupportStorage(settings.GetConnectionString("Support")
                                   ?? throw new InvalidOperationException("Configure ConnectionStrings:Support."));
builder.Services.AddSupportAudio(settings);
builder.Services.AddSupportRuntime(settings, runWorkers: true);

using var host = builder.Build();
await using (var scope = host.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.VerifySupportSchemaAsync();
}

await host.RunAsync();
