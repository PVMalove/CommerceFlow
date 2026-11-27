using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.Messaging.RabbitMq.Events;
using RabbitMQ.Client;

namespace ProductsFlow.Support.Infrastructure.Privacy;

internal sealed class SupportIdentityDeletionWorker : BackgroundService
{
    private readonly IConnectionFactory connections;
    private readonly RabbitMqEventConsumerFactory consumers;
    private readonly IServiceScopeFactory scopes;
    private readonly ILogger<SupportIdentityDeletionWorker> logger;

    public SupportIdentityDeletionWorker(IConnectionFactory connections, RabbitMqEventConsumerFactory consumers,
        IServiceScopeFactory scopes, ILogger<SupportIdentityDeletionWorker> logger)
    {
        this.connections = connections;
        this.consumers = consumers;
        this.scopes = scopes;
        this.logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await this.connections.CreateConnectionAsync(stoppingToken);
                var queue = await this.consumers.DeclareAsync(connection, "support", "support.identity-deletion",
                    ["user.deleted.v1"], Topology.DefaultRetryStages, stoppingToken);
                var retry = Topology.DefaultRetryStages.Keys.Select(stage => $"{queue}.{stage}").ToArray();
                await using var subscription = await this.consumers.StartAsync(connection, queue, HandleAsync, retry,
                    stoppingToken);
                await subscription.Completion.WaitAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                this.logger.LogWarning("Support переподключит подписку на удаление пользователей ({ErrorType}).",
                    exception.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        }
    }

    private async Task HandleAsync(IncomingEvent delivery, CancellationToken cancellationToken)
    {
        if (delivery.EventType != "user.deleted.v1" || delivery.Body.Length > 65536)
        {
            throw new InvalidDataException("Unexpected Identity event.");
        }

        using var document = JsonDocument.Parse(delivery.Body, new JsonDocumentOptions { MaxDepth = 16 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !(root.TryGetProperty("user_id", out var id) || root.TryGetProperty("id", out id)) ||
            id.ValueKind != JsonValueKind.String || !id.TryGetGuid(out var userId) || userId == Guid.Empty)
        {
            throw new InvalidDataException("Identity deletion event has no valid user ID.");
        }

        await using var scope = this.scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ApplySupportUserDeletion>()
            .HandleAsync(userId, cancellationToken);
    }
}
