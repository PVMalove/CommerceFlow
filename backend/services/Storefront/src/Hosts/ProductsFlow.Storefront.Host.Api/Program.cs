using Microsoft.AspNetCore.Server.Kestrel.Core;
using ProductsFlow.Storefront.Host.Api;

var builder = WebApplication.CreateBuilder(args);

var httpPort = builder.Configuration.GetValue("BffApi:HttpPort", 8080);

builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.ListenAnyIP(httpPort, listen => listen.Protocols = HttpProtocols.Http1AndHttp2);
});

builder.Services.AddBffApi(builder.Configuration);

await using var app = builder.Build();
app.MapBffApi();
await app.RunAsync();
