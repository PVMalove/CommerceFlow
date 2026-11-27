using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ProductsFlow.Support.Host.Migrator;
using ProductsFlow.Support.Infrastructure;

var command = SupportMigratorCommand.Parse(args);
var builder = Host.CreateApplicationBuilder();
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(25));
builder.Services.AddSupportMigrator(builder.Configuration);

if (command.PrepareAudioBucket)
{
    builder.Services.AddSupportAudio(builder.Configuration);
}

using var host = builder.Build();
await using var scope = host.Services.CreateAsyncScope();
var runner = scope.ServiceProvider.GetRequiredService<SupportMigrationRunner>();
await runner.ExecuteAsync(command);
