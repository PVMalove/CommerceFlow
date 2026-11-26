using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ProductsFlow.Inventory.Worker.Persistence;
using ProductsFlow.Order.Contracts.Sagas;

namespace ProductsFlow.Inventory.Worker;

/// <summary>
/// Подключает PostgreSQL inbox/outbox и endpoint складских команд.
/// </summary>
public static class InventoryTransportRegistration
{
    /// <summary>
    /// Добавляет контекст транспорта с отдельной историей EF-миграций в базе Inventory.
    /// </summary>
    /// <param name="services">Коллекция зависимостей запускаемого процесса.</param>
    /// <param name="connectionString">То же подключение, которое используют остатки и резервы Inventory.</param>
    public static void AddInventoryInbox(this IServiceCollection services, string connectionString)
    {
        services.AddDbContext<InventoryInboxDbContext>(options => options.UseNpgsql(connectionString,
            postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "inventory_inbox")));
    }

    /// <summary>
    /// Подключает постоянную очередь с дедупликацией и повтором временных ошибок PostgreSQL.
    /// </summary>
    /// <param name="registration">Конфигурация шины MassTransit.</param>
    public static void AddInventoryOrderSagaConsumer(this IBusRegistrationConfigurator registration)
    {
        registration.AddConsumer<InventoryOrderSagaConsumer>()
            .Endpoint(endpoint => endpoint.Name = OrderInventoryCommand.QueueName);

        registration.AddEntityFrameworkOutbox<InventoryInboxDbContext>(outbox =>
        {
            outbox.UsePostgres(enableSchemaCaching: false);
            outbox.DuplicateDetectionWindow = TimeSpan.FromDays(7);
        });

        registration.AddConfigureEndpointsCallback((context, name, endpoint) =>
        {
            if (name != OrderInventoryCommand.QueueName)
            {
                return;
            }

            endpoint.ConfigureConsumeTopology = false;
            endpoint.UseMessageRetry(retry =>
            {
                retry.Handle<NpgsqlException>(exception => exception.IsTransient);
                retry.Handle<DbUpdateException>(exception =>
                    exception.InnerException is NpgsqlException { IsTransient: true }
                        or PostgresException
                        {
                            SqlState: PostgresErrorCodes.UniqueViolation,
                            ConstraintName: "AK_InboxState_MessageId_ConsumerId"
                        });
                retry.Intervals(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(500),
                    TimeSpan.FromSeconds(1));
            });
            endpoint.UseEntityFrameworkOutbox<InventoryInboxDbContext>(context);
        });
    }
}
