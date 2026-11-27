using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Messaging.RabbitMq.Outbox;
using RabbitMQ.Client;

namespace ProductsFlow.Support.Infrastructure.Messaging;

internal sealed class SupportDomainOutboxWorker : BackgroundService
{
    private readonly IConnectionFactory connections;
    private readonly RabbitMqOutboxTransportFactory transports;
    private readonly IServiceProvider services;
    private readonly ILogger<SupportDomainOutboxWorker> logger;

    public SupportDomainOutboxWorker(IConnectionFactory connections, RabbitMqOutboxTransportFactory transports,
        IServiceProvider services, ILogger<SupportDomainOutboxWorker> logger)
    {
        this.connections = connections;
        this.transports = transports;
        this.services = services;
        this.logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await this.connections.CreateConnectionAsync(stoppingToken);
                await using (var topology = await connection.CreateChannelAsync(cancellationToken: stoppingToken))
                {
                    await topology.ExchangeDeclareAsync(Outbox.EventsExchange, ExchangeType.Topic, durable: true,
                        cancellationToken: stoppingToken);
                }

                await using var transport = await this.transports.CreateAsync(connection, stoppingToken);
                var publisher = ActivatorUtilities.CreateInstance<OutboxPublisher>(this.services, transport, 100,
                    TimeSpan.FromSeconds(5));
                while (connection.IsOpen && transport.IsOpen && !stoppingToken.IsCancellationRequested)
                {
                    await publisher.RunOnceAsync(stoppingToken);
                    await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                this.logger.LogWarning("Support повторит публикацию outbox ({ErrorType}).", exception.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        }
    }
}
