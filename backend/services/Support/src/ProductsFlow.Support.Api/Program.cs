using System.Text.Json;
using System.Text.Json.Serialization;
using ProductsFlow.Observability.Middleware;
using ProductsFlow.Support.Api.Authentication;
using ProductsFlow.Support.Api.Http;
using ProductsFlow.Support.Application.Intakes;
using ProductsFlow.Support.Application.Tickets;
using ProductsFlow.Support.Infrastructure;

string[] maintenance = ["--migrate", "--prepare-audio", "--import-python-history"];
var commands = args.Where(maintenance.Contains).ToArray();
if (commands.Length > 1)
{
    throw new ArgumentException("Specify one Support maintenance command.");
}

var command = commands.SingleOrDefault();
var builder = WebApplication.CreateBuilder(args.Where(argument => !maintenance.Contains(argument)).ToArray());
var settings = builder.Configuration;
var services = builder.Services;
services.AddSupportStorage(settings.GetConnectionString("Support")
                           ?? throw new InvalidOperationException("Configure ConnectionStrings:Support."));

if (command is not null)
{
    if (command == "--prepare-audio")
    {
        services.AddSupportAudio(settings);
    }

    await using var host = builder.Build();
    await using var scope = host.Services.CreateAsyncScope();
    var provider = scope.ServiceProvider;
    switch (command)
    {
        case "--migrate":
            await provider.MigrateSupportAsync();
            break;
        case "--prepare-audio":
            await provider.PrepareSupportAudioAsync();
            break;
        case "--import-python-history":
            await provider.VerifySupportSchemaAsync();
            var source = settings.GetConnectionString("LegacySupport")
                         ?? throw new InvalidOperationException("Configure ConnectionStrings:LegacySupport.");
            var count = await provider.ImportSupportHistoryAsync(source, host.Lifetime.ApplicationStopping);
            host.Logger.LogInformation("Импортировано обращений Support: {TicketCount}", count);
            break;
    }

    return;
}

var mode = settings["Support:Mode"] ?? "all";
if (mode is not ("all" or "api" or "worker"))
{
    throw new InvalidOperationException("Support:Mode must be api, worker or all.");
}

var runApi = mode != "worker";
services.AddSupportAudio(settings);
services.AddSupportRuntime(settings, mode != "api");
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = SupportAudioUpload.MaxBytes + 1024);
services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(
    new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false)));
if (runApi)
{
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
    services.AddScoped<ReadSupportTickets>();
    services.AddScoped<ChangeSupportTicket>();
    services.AddScoped<SupportRealtime>();
}

await using var app = builder.Build();
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.VerifySupportSchemaAsync();
}

app.UseMiddleware<RequestContextMiddleware>();
app.UseExceptionHandler(exceptionApp =>
    exceptionApp.Run(context => Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable)
        .ExecuteAsync(context)));
app.MapGet("/healthz", () => Results.Ok());

if (runApi)
{
    app.UseWebSockets();
    app.MapSupportEndpoints();
}

await app.RunAsync();

string Required(string name)
{
    return settings[name] is { Length: > 0 } value
        ? value
        : throw new InvalidOperationException($"Configure {name}.");
}
