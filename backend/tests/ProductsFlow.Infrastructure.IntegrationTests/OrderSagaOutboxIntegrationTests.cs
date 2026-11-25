using Npgsql;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.Messaging.RabbitMq.Publishers;
using ProductsFlow.Messaging.RabbitMq.Topology;
using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Infrastructure.Outbox;
using ProductsFlow.Order.Infrastructure.Transactions;
using ProductsFlow.TestSupport.Containers;
using RabbitMQ.Client;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Проверки доменных правил и контрактов: OrderSagaOutboxIntegration.
/// </summary>
public class OrderSagaOutboxIntegrationTests
{
    /// <summary>
    /// Проверяет подтверждения RabbitMQ и планирование повтора команд без маршрута.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task PublisherConfirmsRoutedCommandsAndRetriesUnroutableCommandsAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await using var rabbit = TestInfrastructure.RabbitMq();
        await Task.WhenAll(postgres.StartAsync(), rabbit.StartAsync());
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await ApplySchemaAsync(source);
        var orderId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        await using (var unit = await PostgresCheckoutUnitOfWork.BeginAsync(source))
        {
            await unit.SagaCommandOutbox.EnqueueAsync(orderId, [OrderLine.CreateFromKopecks(Guid.NewGuid(), productId, 2, 100).Value]);
            await unit.SagaCommandOutbox.EnqueueAuthorizationAsync(orderId, 200, "success");
            await unit.CommitAsync();
        }
        var factory = new ConnectionFactory { Uri = new Uri(rabbit.GetConnectionString()) };
        await using var connection = await factory.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();
        var queue = await Topology.DeclareCommandAsync(new RabbitMqTopologyChannel(channel), "inventory.reserve.v1");
        await using var transport = await RabbitMqCommandPublisher.CreateAsync(connection);
        await new PostgresSagaOutboxPublisher(source, transport, TimeProvider.System).RunOnceAsync();

        Guid commandId;
        await using (var query = source.CreateCommand("SELECT id, command_type, published_at, attempts, next_attempt_at FROM reservation_outbox ORDER BY command_type"))
        await using (var reader = await query.ExecuteReaderAsync())
        {
            Assert.True(await reader.ReadAsync());
            commandId = reader.GetGuid(0);
            Assert.Equal("inventory.reserve.v1", reader.GetString(1));
            Assert.False(reader.IsDBNull(2));
            Assert.Equal(0, reader.GetInt32(3));
            Assert.True(await reader.ReadAsync());
            Assert.Equal("payment.authorize.v1", reader.GetString(1));
            Assert.True(reader.IsDBNull(2));
            Assert.Equal(1, reader.GetInt32(3));
            Assert.False(reader.IsDBNull(4));
        }
        var message = await channel.BasicGetAsync(queue, autoAck: false);
        Assert.NotNull(message);
        var envelope = CommandEnvelope.Parse(message.Body.Span, message.BasicProperties.MessageId, message.BasicProperties.Type);
        Assert.Equal(commandId, envelope.CommandId);
        Assert.Equal(commandId, envelope.CausationId);
        Assert.Equal(orderId.ToString(), envelope.CorrelationId);
        Assert.Equal(productId.ToString(), envelope.Payload.GetProperty("lines")[0].GetProperty("product_id").GetString());
        await channel.BasicAckAsync(message.DeliveryTag, multiple: false);
    }

    /// <summary>
    /// Проверяет разделение команд между конкурентными издателями через SKIP LOCKED.
    /// </summary>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    [Fact]
    public async Task ConcurrentPublishersSkipLockedCommandsAsync()
    {
        await using var postgres = TestInfrastructure.PostgreSql();
        await postgres.StartAsync();
        await using var source = NpgsqlDataSource.Create(postgres.GetConnectionString());
        await ApplySchemaAsync(source);
        await using (var unit = await PostgresCheckoutUnitOfWork.BeginAsync(source))
        {
            await unit.SagaCommandOutbox.EnqueueReleaseAsync(Guid.NewGuid());
            await unit.CommitAsync();
        }
        var transport = new BlockingPublisher();
        var first = new PostgresSagaOutboxPublisher(source, transport, TimeProvider.System).RunOnceAsync();
        await transport.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await new PostgresSagaOutboxPublisher(source, transport, TimeProvider.System).RunOnceAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, transport.Calls);
        transport.Resume.TrySetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(10));
        await using var verify = source.CreateCommand("SELECT count(*) FROM reservation_outbox WHERE published_at IS NOT NULL");
        Assert.Equal(1L, (long)(await verify.ExecuteScalarAsync())!);
    }

    private static async Task ApplySchemaAsync(NpgsqlDataSource source)
    {
        var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Migrations", "Order", "001_initial.sql"));
        await using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class BlockingPublisher : ICommandPublisher
    {
        /// <summary>
        /// Сигнал начала публикации для синхронизации теста.
        /// </summary>
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>
        /// Сигнал продолжения заблокированной тестовой публикации.
        /// </summary>
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>
        /// Число вызовов тестового адаптера.
        /// </summary>
        public int Calls { get; private set; }
        /// <summary>
        /// Публикует сообщение и возвращает подтверждение транспорта.
        /// </summary>
        /// <param name="command">Конверт команды с ключами корреляции и дедупликации.</param>
        /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
        /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — <c>true</c> после подтверждённой отправки; <c>false</c> при неподтверждённой или немаршрутизируемой публикации.</returns>
        public async Task<bool> PublishAsync(CommandEnvelope command, CancellationToken cancellationToken = default)
        {
            Calls++;
            Started.TrySetResult();
            await Resume.Task.WaitAsync(cancellationToken);
            return true;
        }
    }
}
