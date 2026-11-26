using ProductsFlow.Identity.Host.Api;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddIdentityApi(builder.Configuration, builder.Environment.IsEnvironment("Testing"));
await using var app = builder.Build();
app.MapIdentityApi();
await app.RunAsync();
