using Microsoft.AspNetCore.Server.Kestrel.Core;
using ProductsFlow.Identity.Host.Api;

var builder = WebApplication.CreateBuilder(args);
var httpPort = builder.Configuration.GetValue("IdentityApi:HttpPort", 8080);
var grpcPort = builder.Configuration.GetValue("IdentityApi:GrpcPort", 8081);

builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = 1 * 1024 * 1024;
    options.ListenAnyIP(httpPort, listen => listen.Protocols = HttpProtocols.Http1);
    options.ListenAnyIP(grpcPort, listen => listen.Protocols = HttpProtocols.Http2);
});
builder.Services.AddIdentityApi(builder.Configuration, builder.Environment.IsEnvironment("Testing"));
await using var app = builder.Build();
app.MapIdentityApi();
await app.RunAsync();
