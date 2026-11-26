using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ProductsFlow.Identity.Host.Migrator;

var command = IdentityMigratorCommand.Parse(args);
var builder = Host.CreateApplicationBuilder();
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(25));
builder.Services.AddIdentityMigrator(builder.Configuration);

using var host = builder.Build();
await using var scope = host.Services.CreateAsyncScope();
var runner = scope.ServiceProvider.GetRequiredService<IdentityMigrationRunner>();
await runner.ExecuteAsync(command);
