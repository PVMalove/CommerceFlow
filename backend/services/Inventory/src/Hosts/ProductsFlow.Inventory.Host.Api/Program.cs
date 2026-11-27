using ProductsFlow.Inventory.Host.Api;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = 1 * 1024 * 1024;
});
builder.Services.AddInventoryApi(builder.Configuration);

var app = builder.Build();
app.MapInventoryApi();

await app.RunAsync();
