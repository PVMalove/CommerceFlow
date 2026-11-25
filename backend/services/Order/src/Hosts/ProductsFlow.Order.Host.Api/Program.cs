using Microsoft.AspNetCore.Server.Kestrel.Core;
using ProductsFlow.Order.Host.Api;

var builder = WebApplication.CreateBuilder(args);

var httpPort = builder.Configuration.GetValue("OrderApi:HttpPort", 8080);

builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.ListenAnyIP(httpPort, listen => listen.Protocols = HttpProtocols.Http1);
});

builder.Services.AddOrderApi(builder.Configuration);

await using var app = builder.Build();
app.MapOrderApi();
await app.RunAsync();
