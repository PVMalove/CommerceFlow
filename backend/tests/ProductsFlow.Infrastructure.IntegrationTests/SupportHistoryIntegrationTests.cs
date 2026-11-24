using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Messaging.RabbitMq.Events;
using ProductsFlow.Support.Application.Tickets;
using ProductsFlow.Support.Domain.Aggregates;
using ProductsFlow.Support.Domain.Snapshots;
using ProductsFlow.Support.Domain.ValueObjects;
using ProductsFlow.Support.Infrastructure;
using ProductsFlow.Support.Infrastructure.History;
using ProductsFlow.Support.Infrastructure.Persistence;
using ProductsFlow.TestSupport.Containers;
using RabbitMQ.Client;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Проверяет переключение с Python и обработку переписки и удаления через PostgreSQL и RabbitMQ.
/// </summary>
public sealed class SupportHistoryIntegrationTests
{
    /// <summary>
    /// Переносит реальные строки схемы Python дважды и сохраняет идентификаторы, даты и мягкое удаление.
    /// </summary>
    [Fact]
    public async Task ImportsLegacyHistoryWithoutChangingSourceOrDuplicatingRowsAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        var destination = postgres.GetConnectionString();
        var source = new NpgsqlConnectionStringBuilder(destination) { Database = "legacy_support" }.ConnectionString;
        var options = new DbContextOptionsBuilder<LegacySupportDbContext>().UseNpgsql(source).Options;

        var author = Guid.NewGuid();
        var id = Guid.NewGuid();
        var firstId = Guid.NewGuid();
        var deletedId = Guid.NewGuid();
        var created = DateTimeOffset.Parse("2025-01-30T12:12:12Z");
        await using (var database = new LegacySupportDbContext(options))
        {
            await database.Database.EnsureCreatedAsync();
            database.Tickets.Add(new LegacyTicket
            {
                Id = id, AuthorId = author, Subject = "Историческое обращение", Status = "CLOSED", CreatedAt = created
            });
            database.Messages.AddRange(new TicketMessageState(firstId, id, author, "Первое сообщение", created, false, false),
                new TicketMessageState(deletedId, id, null, "Старое скрытое содержимое", created.AddMinutes(2), false, true));
            await database.SaveChangesAsync();
        }

        var registrations = new ServiceCollection();
        registrations.AddSupportStorage(destination);
        await using var services = registrations.BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var target = provider.GetRequiredService<SupportDbContext>();
        await target.GetService<IMigrator>().MigrateAsync("20261122160758_InitialSupport");
        var previous = Ticket.Create(author, "Текущая карточка", "Ранее сохранённый текст").Value;
        target.Tickets.Add(SupportTicketRow.Create(previous));
        await target.SaveChangesAsync();
        target.ChangeTracker.Clear();
        await provider.MigrateSupportAsync();
        Assert.Equal(1, await provider.ImportSupportHistoryAsync(source));
        Assert.Equal(0, await provider.ImportSupportHistoryAsync(source));
        Assert.Equal(2, await target.Tickets.CountAsync());
        Assert.Equal(previous.Subject, (await target.Tickets.FindAsync(previous.Id))!.Subject);

        var persisted = await target.Tickets.SingleAsync(row => row.Id == id);
        Assert.Equal(TicketStatus.Closed, persisted.Status);
        Assert.Equal(created, persisted.CreatedAt);
        Assert.Equal(author, persisted.AuthorId);
        var messages = persisted.Restore().Messages;
        Assert.Equal(new[] { firstId, deletedId }, messages.Select(message => message.Id));
        Assert.True(messages[1].IsDeleted);
        Assert.Equal("[Сообщение удалено]", messages[1].Body);
        Assert.Null(messages[1].AuthorId);
        Assert.Equal(created.AddMinutes(2), messages[1].CreatedAt);

        await using var unchanged = new LegacySupportDbContext(options);
        Assert.Equal(2, await unchanged.Messages.CountAsync());
    }

    /// <summary>
    /// Проверяет права, курсоры, события, обезличивание авторов и повторную доставку удаления.
    /// </summary>
    [Fact]
    public async Task HandlesConversationModerationAndRepeatedDeletionOnRealBrokerAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await using var rabbit = TestInfrastructure.RabbitMq();
        await using var redis = TestInfrastructure.Redis();
        await Task.WhenAll(postgres.StartAsync(), rabbit.StartAsync(), redis.StartAsync());

        var rabbitUri = new Uri(rabbit.GetConnectionString());
        var connectionFactory = new ConnectionFactory { Uri = rabbitUri };
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["RabbitMq:Address"] = new UriBuilder("rabbitmq", rabbitUri.Host, rabbitUri.Port).Uri.AbsoluteUri,
            ["RabbitMq:Username"] = connectionFactory.UserName,
            ["RabbitMq:Password"] = connectionFactory.Password,
            ["Redis:Connection"] = redis.GetConnectionString(),
            ["Audio:Endpoint"] = "http://127.0.0.1:1",
            ["Audio:AccessKey"] = "fixture-key",
            ["Audio:SecretKey"] = "fixture-secret",
            ["Whisper:BaseAddress"] = "http://127.0.0.1:1"
        });
        builder.Services.AddSupportStorage(postgres.GetConnectionString());
        builder.Services.AddSupportAudio(builder.Configuration);
        builder.Services.AddSupportRuntime(builder.Configuration, runWorkers: true);
        builder.Services.AddScoped<ChangeSupportTicket>();
        builder.Services.AddScoped<ReadSupportTickets>();
        using var host = builder.Build();

        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.MigrateSupportAsync();
        }

        await using var broker = await connectionFactory.CreateConnectionAsync();
        var factory = host.Services.GetRequiredService<RabbitMqEventConsumerFactory>();
        await factory.DeclareAsync(broker, "support", "support.identity-deletion", ["user.deleted.v1"],
            Topology.DefaultRetryStages);

        await using var channel = await broker.CreateChannelAsync();
        var events = await channel.QueueDeclareAsync("", durable: false, exclusive: true, autoDelete: true);
        await channel.QueueBindAsync(events.QueueName, Outbox.EventsExchange, "ticket.message_edited.v1");
        await host.StartAsync();
        try
        {
            var owner = new SupportActor(Guid.NewGuid(), false);
            var operatorActor = new SupportActor(Guid.NewGuid(), true);
            var visitor = new SupportActor(Guid.NewGuid(), false);

            var closed = (await RunAsync<ChangeSupportTicket, TicketDetail>(host, async command =>
                (await command.CreateAsync(owner, "Закрытое", "Первый текст", default)).Value)).Ticket;
            var open = (await RunAsync<ChangeSupportTicket, TicketDetail>(host, async command =>
                (await command.CreateAsync(owner, "Открытое", "Первый текст", default)).Value)).Ticket;
            var other = (await RunAsync<ChangeSupportTicket, TicketDetail>(host, async command =>
                (await command.CreateAsync(visitor, "Чужое", "Чужое первое сообщение", default)).Value)).Ticket;

            var history = await RunAsync<ReadSupportTickets, TicketHistoryPage<SupportTicketView>>(host,
                async query => (await query.HistoryAsync(owner, false, new TicketPageRequest(1), default)).Value);
            Assert.Single(history.Items);
            Assert.NotNull(history.Next);
            var next = await RunAsync<ReadSupportTickets, TicketHistoryPage<SupportTicketView>>(host,
                async query => (await query.HistoryAsync(owner, false, new TicketPageRequest(1, After: history.Next),
                    default)).Value);
            Assert.Single(next.Items);
            Assert.NotEqual(history.Items[0].Id, next.Items[0].Id);
            Assert.NotNull(next.Previous);

            await RunAsync<ChangeSupportTicket, bool>(host, async command =>
                (await command.AddAsync(other.Id, owner with { IsOperator = true }, "Ответ оператора", default)).IsSuccess);
            var initial = await ReadAsync(host, closed.Id, owner);
            var messageId = Assert.Single(initial.Messages.Items).Id;
            var denied = await RunAsync<ChangeSupportTicket, string>(host, async command =>
                (await command.EditAsync(closed.Id, messageId, operatorActor, "Чужая правка", default)).Error.Code);
            Assert.Equal("message_not_found", denied);
            Assert.True(await RunAsync<ChangeSupportTicket, bool>(host, async command =>
                (await command.EditAsync(closed.Id, messageId, owner, "Исправление", default)).IsSuccess));

            var edited = await WaitAsync(async () => await channel.BasicGetAsync(events.QueueName, autoAck: true));
            Assert.DoesNotContain("Исправление", System.Text.Encoding.UTF8.GetString(edited.Body.ToArray()));
            Assert.Contains(messageId.ToString(), System.Text.Encoding.UTF8.GetString(edited.Body.ToArray()));

            foreach (var status in new[] { TicketStatus.InProgress, TicketStatus.Resolved, TicketStatus.Closed })
            {
                Assert.True(await RunAsync<ChangeSupportTicket, bool>(host, async command =>
                    (await command.StatusAsync(closed.Id, operatorActor, status, null, default)).IsSuccess));
            }
            Assert.False(await RunAsync<ChangeSupportTicket, bool>(host, async command =>
                (await command.DeleteAsync(closed.Id, messageId, owner, default)).IsSuccess));
            Assert.True(await RunAsync<ChangeSupportTicket, bool>(host, async command =>
                (await command.DeleteAsync(closed.Id, messageId, operatorActor, default)).IsSuccess));
            var moderated = await ReadAsync(host, closed.Id, operatorActor);
            var removed = Assert.Single(moderated.Messages.Items);
            Assert.True(removed.IsDeleted);
            Assert.Equal("[Сообщение удалено]", removed.Body);

            var body = JsonSerializer.SerializeToUtf8Bytes(new { user_id = owner.Id });
            for (var i = 1; i <= 2; i++)
            {
                var properties = new BasicProperties { Type = "user.deleted.v1", MessageId = i.ToString() };
                await channel.BasicPublishAsync(Outbox.EventsExchange, "user.deleted.v1", true, properties, body);
            }

            await WaitAsync(async () =>
            {
                var state = await ReadAsync(host, open.Id, operatorActor);
                return state.Ticket.AuthorId is null ? state : null;
            });
            var anonymized = await ReadAsync(host, open.Id, operatorActor);
            Assert.Equal(TicketStatus.Closed, anonymized.Ticket.Status);
            Assert.All(anonymized.Messages.Items, message => Assert.Null(message.AuthorId));
            Assert.Single(anonymized.Messages.Items, message => message.IsSystem);

            var otherThread = await ReadAsync(host, other.Id, visitor);
            Assert.Equal(visitor.Id, otherThread.Ticket.AuthorId);
            Assert.Null(Assert.Single(otherThread.Messages.Items, message => message.Body == "Ответ оператора").AuthorId);
            Assert.False(await RunAsync<ChangeSupportTicket, bool>(host, async command =>
                (await command.CreateAsync(owner, "Повтор", "Нельзя восстановить автора", default)).IsSuccess));
        }
        finally
        {
            await host.StopAsync();
        }
    }

    private static Task<TicketDetail> ReadAsync(IHost host, Guid id, SupportActor actor)
    {
        return RunAsync<ReadSupportTickets, TicketDetail>(host, async query =>
            (await query.DetailAsync(id, actor, false, new TicketPageRequest(20), default)).Value);
    }

    private static async Task<T> WaitAsync<T>(Func<Task<T?>> read) where T : class
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        while (true)
        {
            if (await read() is { } result)
            {
                return result;
            }

            await Task.Delay(100, timeout.Token);
        }
    }

    private static async Task<TResult> RunAsync<THandler, TResult>(IHost host, Func<THandler, Task<TResult>> action)
        where THandler : notnull
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<THandler>());
    }
}
