using ProductsFlow.Support.Api.Http;
using ProductsFlow.Support.Application;
using ProductsFlow.Support.Application.Intakes;
using ProductsFlow.Support.Host.Api;
using ProductsFlow.Support.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
var settings = builder.Configuration;
var services = builder.Services;

var connectionString = settings["SupportPostgres:ConnectionString"]
    ?? settings.GetConnectionString("Support")
    ?? throw new InvalidOperationException("Configure SupportPostgres:ConnectionString or ConnectionStrings:Support.");
var readOnlyConnectionString = settings["SupportPostgres:ReadOnlyConnectionString"]
    ?? settings.GetConnectionString("SupportReadOnly");

services.AddSupportHostApi(settings);
services.AddSupportAllUseCases();
services.AddSupportStorage(connectionString, readOnlyConnectionString);
services.AddSupportAudio(settings);
services.AddSupportRuntime(settings, runWorkers: false);

builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = SupportAudioUpload.MaxBytes + 1024;
});

var identityUri = new Uri(Required("Identity:BaseAddress"));
if (!Uri.TryCreate(Required("Support:PublicOrigin"), UriKind.Absolute, out var origin) ||
    (origin.Scheme != Uri.UriSchemeHttps &&
     !(origin.Scheme == Uri.UriSchemeHttp && origin.IsLoopback)))
{
    throw new InvalidOperationException(
        "Support:PublicOrigin must use HTTPS, or HTTP on loopback for development.");
}

services.AddSupportIdentity(
    settings,
    identityUri,
    allowLoopbackHttp: builder.Environment.IsEnvironment("Testing") || builder.Environment.IsDevelopment());
services.AddScoped<SupportRealtime>();

await using var app = builder.Build();
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.VerifySupportSchemaAsync();
}

app.MapSupportApi();
await app.RunAsync();

string Required(string name)
{
    return settings[name] is { Length: > 0 } value
        ? value
        : throw new InvalidOperationException($"Configure {name}.");
}
