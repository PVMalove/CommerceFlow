using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Messaging.RabbitMq;
using System.Text;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Messaging.RabbitMq.Topology;
using ProductsFlow.Messaging.RabbitMq.Outbox;
using ProductsFlow.TestSupport.Containers;
using RabbitMQ.Client;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Проверки доменных правил и контрактов: TopologyIntegration.
/// </summary>
public class TopologyIntegrationTests
{
    /// <summary>
    /// Проверяет маршрутизацию команды и безопасное повторное объявление топологии.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task DeclaredCommandTopologyRoutesAndSupportsIdempotentRedeclarationAsync()
    {
        await using var container = TestInfrastructure.RabbitMq();
        await container.StartAsync();
        var factory = new ConnectionFactory
        {
            Uri = new Uri(container.GetConnectionString())
        };
        await using var connection = await factory.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();
        var topology = new RabbitMqTopologyChannel(channel);
        var queue = await Topology.DeclareCommandAsync(topology, "test.capture.v1", new Dictionary<string, int> { ["retry.5s"] = 100 });
        Assert.Equal(queue, await Topology.DeclareCommandAsync(topology, "test.capture.v1", new Dictionary<string, int> { ["retry.5s"] = 100 }));
        await channel.BasicPublishAsync(Outbox.CommandsExchange, "test.capture.v1", Encoding.UTF8.GetBytes("test"));
        BasicGetResult? response = null;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (response is null && !deadline.IsCancellationRequested)
        {
            response = await channel.BasicGetAsync(queue, autoAck: false);
            if (response is null)
            {
                await Task.Delay(50);
            }
        }

        Assert.NotNull(response);
        Assert.Equal("test", Encoding.UTF8.GetString(response.Body.Span));
        await channel.BasicAckAsync(response.DeliveryTag, multiple: false);
        await channel.QueueDeclarePassiveAsync(queue + ".retry.5s");
        await channel.QueueDeclarePassiveAsync(queue + ".dlq");
        var eventsQueue = await Topology.DeclareEventsAsync(topology, "test-service", routingKeys: ["user.registered.v1"]);
        await using var services = new ServiceCollection().AddRabbitMqOutboxTransport().BuildServiceProvider();
        await using var transport = await services.GetRequiredService<RabbitMqOutboxTransportFactory>().CreateAsync(connection);
        var row = new OutboxMessage(42, "User", Guid.NewGuid(), "user.registered.v1", new Dictionary<string, object?> { ["example"] = "value" }, DateTimeOffset.UtcNow);
        Assert.True(await transport.PublishAsync(row, CancellationToken.None));
        BasicGetResult? delivered = null;
        using var eventDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (delivered is null && !eventDeadline.IsCancellationRequested)
        {
            delivered = await channel.BasicGetAsync(eventsQueue, autoAck: false);
            if (delivered is null)
            {
                await Task.Delay(50);
            }
        }

        Assert.NotNull(delivered);
        Assert.Equal("42", delivered.BasicProperties.MessageId);
        Assert.Equal("user.registered.v1", delivered.BasicProperties.Type);
        Assert.Equal(DeliveryModes.Persistent, delivered.BasicProperties.DeliveryMode);
        await channel.BasicAckAsync(delivered.DeliveryTag, multiple: false);
        Assert.False(await transport.PublishAsync(row with { EventType = "no.route.v1" }, CancellationToken.None));
    }
}
