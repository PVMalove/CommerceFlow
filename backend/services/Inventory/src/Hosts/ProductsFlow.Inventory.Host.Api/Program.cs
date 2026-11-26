using ProductsFlow.Inventory.Host.Api;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddInventoryApi(builder.Configuration);

var app = builder.Build();
app.MapInventoryApi();

await app.RunAsync();
