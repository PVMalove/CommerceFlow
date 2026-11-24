using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ProductsFlow.Inventory.Application;
using ProductsFlow.Inventory.Infrastructure;
using ProductsFlow.Inventory.Worker;
using ProductsFlow.Inventory.Worker.Persistence;

var builder = Host.CreateApplicationBuilder(args.Where(argument => argument != "--migrate").ToArray());
var connectionString = builder.Configuration.GetConnectionString("Inventory")
                       ?? throw new InvalidOperationException("Configure ConnectionStrings:Inventory.");
var migrateOnly = args.Contains("--migrate", StringComparer.Ordinal);
builder.Services.AddInventoryInbox(connectionString);

if (!migrateOnly)
{
    var rabbitAddress = builder.Configuration["RabbitMq:Address"]
                        ?? throw new InvalidOperationException("Configure RabbitMq:Address.");
    var rabbitUsername = builder.Configuration["RabbitMq:Username"]
                         ?? throw new InvalidOperationException("Configure RabbitMq:Username.");
    var rabbitPassword = builder.Configuration["RabbitMq:Password"]
                         ?? throw new InvalidOperationException("Configure RabbitMq:Password.");

    builder.Services.AddInventoryInfrastructure(connectionString);
    builder.Services.AddInventoryApplication(options =>
        builder.Configuration.GetSection("Inventory:Reservation").Bind(options));
    builder.Services.Configure<MassTransitHostOptions>(options =>
    {
        options.WaitUntilStarted = true;
        options.StartTimeout = TimeSpan.FromSeconds(30);
        options.StopTimeout = TimeSpan.FromSeconds(30);
    });
    builder.Services.AddMassTransit(registration =>
    {
        registration.AddInventoryOrderSagaConsumer();
        registration.UsingRabbitMq((context, bus) =>
        {
            bus.Host(new Uri(rabbitAddress), host =>
            {
                host.Username(rabbitUsername);
                host.Password(rabbitPassword);
            });
            bus.ConfigureEndpoints(context);
        });
    });
}

using var host = builder.Build();
await using (var scope = host.Services.CreateAsyncScope())
{
    var database = scope.ServiceProvider.GetRequiredService<InventoryInboxDbContext>();

    if (migrateOnly)
    {
        await database.Database.MigrateAsync();
        return;
    }

    if ((await database.Database.GetPendingMigrationsAsync()).Any())
    {
        throw new InvalidOperationException(
            "Apply Inventory inbox migrations with --migrate before starting the worker.");
    }
}

await host.RunAsync();
