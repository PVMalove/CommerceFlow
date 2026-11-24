using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Npgsql;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Messaging.RabbitMq.Consumers;
using ProductsFlow.Messaging.RabbitMq.Topology;
using ProductsFlow.Messaging.RabbitMq.Publishers;
using ProductsFlow.Persistence.Postgres.Inbox;
using ProductsFlow.TestSupport.Containers;
using RabbitMQ.Client;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Проверки доменных правил и контрактов: CommandConsumerIntegration.
/// </summary>
public class CommandConsumerIntegrationTests
{
    /// <summary>
    /// Проверяет повторы, дедупликацию команд и dead-letter после исчерпания попыток.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task ConsumerRetriesAndDeduplicatesCommandsAndDeadLettersFailuresAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await using var rabbit = TestInfrastructure.RabbitMq();
        await Task.WhenAll(postgres.StartAsync(), rabbit.StartAsync());
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await using (var setup = source.CreateCommand("""
            CREATE TABLE inbox_messages (command_id uuid PRIMARY KEY, command_type text NOT NULL, causation_id uuid NOT NULL, correlation_id text NOT NULL, trace_context text, processed_at timestamptz NOT NULL DEFAULT now());
            CREATE TABLE business_effect (id uuid PRIMARY KEY);
            """))
        {
            await setup.ExecuteNonQueryAsync();
        }

        var factory = new ConnectionFactory { Uri = new Uri(rabbit.GetConnectionString()) };
        await using var connection = await factory.CreateConnectionAsync();
        await using var setupChannel = await connection.CreateChannelAsync();
        var stages = new Dictionary<string, int> { ["retry.5s"] = 100, ["retry.30s"] = 100, ["retry.2m"] = 100 };
        const string commandType = "test.consumer.v1";
        var queue = await Topology.DeclareCommandAsync(new RabbitMqTopologyChannel(setupChannel), commandType, stages);
        var processor = new CommandProcessor(new PostgresCommandTransactionFactory(source));
        var attempts = new ConcurrentDictionary<Guid, int>();
        var transportErrors = new ConcurrentQueue<Exception>();
        using var payload = JsonDocument.Parse("{}");
        var first = new CommandEnvelope(Guid.NewGuid(), commandType, Guid.NewGuid(), "first", payload.RootElement.Clone());
        var barrier = new CommandEnvelope(Guid.NewGuid(), commandType, Guid.NewGuid(), "barrier", payload.RootElement.Clone());
        var poison = new CommandEnvelope(Guid.NewGuid(), commandType, Guid.NewGuid(), "poison", payload.RootElement.Clone());
        var barrierHandled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task HandleAsync(ICommandTransaction transaction, CommandEnvelope command, CancellationToken ct)
        {
            var count = attempts.AddOrUpdate(command.CommandId, 1, (_, n) => n + 1);
            var postgresTransaction = Assert.IsAssignableFrom<IPostgresCommandTransaction>(transaction);
            await using var insert = new NpgsqlCommand("INSERT INTO business_effect (id) VALUES (@id)", postgresTransaction.Connection, postgresTransaction.Transaction);
            insert.Parameters.AddWithValue("id", command.CommandId);
            await insert.ExecuteNonQueryAsync(ct);
            if (command.CommandId == poison.CommandId || (command.CommandId == first.CommandId && count == 1))
            {
                throw new InvalidOperationException("Transient test failure");
            }
            if (command.CommandId == barrier.CommandId) barrierHandled.TrySetResult();
        }

        await using var consumer = await RabbitMqCommandConsumer.StartAsync(connection, queue, processor, HandleAsync, stages.Keys.ToArray(), transportErrors.Enqueue);
        await using var publisher = await RabbitMqCommandPublisher.CreateAsync(connection);
        async Task PublishAsync(CommandEnvelope command)
        {
            Assert.True(await publisher.PublishAsync(command));
        }

        string? traceparent;
        using (var activity = new Activity("checkout").SetIdFormat(ActivityIdFormat.W3C).Start())
        {
            traceparent = activity.Id;
            await PublishAsync(first);
        }
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (attempts.GetValueOrDefault(first.CommandId) < 2)
        {
            await Task.Delay(50, deadline.Token);
        }
        await PublishAsync(first);
        await PublishAsync(barrier);
        await barrierHandled.Task.WaitAsync(deadline.Token);
        await PublishAsync(poison);

        BasicGetResult? dead = null;
        while (dead is null)
        {
            dead = await setupChannel.BasicGetAsync(queue + ".dlq", autoAck: false, deadline.Token);
            if (dead is null) await Task.Delay(50, deadline.Token);
        }
        await setupChannel.BasicAckAsync(dead.DeliveryTag, multiple: false);
        Assert.Equal(poison.CommandId.ToString(), dead.BasicProperties.MessageId);
        Assert.Equal(2, attempts[first.CommandId]);
        Assert.Equal(1, attempts[barrier.CommandId]);
        Assert.Equal(4, attempts[poison.CommandId]);
        Assert.Empty(transportErrors);
        await using var verify = source.CreateCommand("SELECT (SELECT count(*) FROM inbox_messages), (SELECT count(*) FROM business_effect)");
        await using var reader = await verify.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(2, reader.GetInt64(0));
        Assert.Equal(2, reader.GetInt64(1));
        await reader.DisposeAsync();
        await using var traceQuery = source.CreateCommand("SELECT trace_context FROM inbox_messages WHERE command_id = @id");
        traceQuery.Parameters.AddWithValue("id", first.CommandId);
        using var trace = JsonDocument.Parse((string)(await traceQuery.ExecuteScalarAsync())!);
        Assert.Equal(traceparent, trace.RootElement.GetProperty("traceparent").GetString());
        Assert.False(await publisher.PublishAsync(first with { CommandType = "no.route.v1" }));
    }
}
