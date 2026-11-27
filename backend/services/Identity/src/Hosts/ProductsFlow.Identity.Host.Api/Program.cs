using ProductsFlow.Identity.Host.Api;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = 1 * 1024 * 1024;
});
builder.Services.AddIdentityApi(builder.Configuration, builder.Environment.IsEnvironment("Testing"));
await using var app = builder.Build();
app.MapIdentityApi();
await app.RunAsync();
