using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ProductsFlow.Order.Sagas;
using ProductsFlow.Order.Sagas.Persistence;

var builder = Host.CreateApplicationBuilder(args.Where(argument => argument != "--migrate").ToArray());
var connectionString = builder.Configuration.GetConnectionString("OrderSaga")
                       ?? throw new InvalidOperationException("Configure ConnectionStrings:OrderSaga.");
var migrateOnly = args.Contains("--migrate", StringComparer.Ordinal);
if (migrateOnly)
{
    builder.Services.AddOrderSagaPersistence(connectionString);
}
else
{
    var address = builder.Configuration["RabbitMq:Address"]
                  ?? throw new InvalidOperationException("Configure RabbitMq:Address.");
    var username = builder.Configuration["RabbitMq:Username"]
                   ?? throw new InvalidOperationException("Configure RabbitMq:Username.");
    var password = builder.Configuration["RabbitMq:Password"]
                   ?? throw new InvalidOperationException("Configure RabbitMq:Password.");
    builder.Services.AddOrderSaga(connectionString, new Uri(address), username, password,
        builder.Configuration.GetSection("OrderSaga").Get<OrderSagaOptions>());
}

using var host = builder.Build();
await using (var scope = host.Services.CreateAsyncScope())
{
    var database = scope.ServiceProvider.GetRequiredService<OrderSagaDbContext>();
    if (migrateOnly)
    {
        await database.Database.MigrateAsync();
        return;
    }

    if ((await database.Database.GetPendingMigrationsAsync()).Any())
    {
        throw new InvalidOperationException("Apply order saga migrations with --migrate before starting the worker.");
    }
}

await host.RunAsync();
