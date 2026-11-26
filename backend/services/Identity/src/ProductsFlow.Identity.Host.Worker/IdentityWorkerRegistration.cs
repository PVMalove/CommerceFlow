using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using ProductsFlow.Identity.Infrastructure.Deactivation;
using ProductsFlow.Identity.Infrastructure.Observability;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Messaging.RabbitMq;
using ProductsFlow.Identity.Infrastructure.Outbox;
using RabbitMQ.Client;

namespace ProductsFlow.Identity.Host.Worker;

/// <summary>Композиция рабочего процесса outbox и подтверждений Identity.</summary>
public static class IdentityWorkerRegistration
{
    /// <summary>Регистрирует worker с выделенным пулом PostgreSQL и подтверждаемой доставкой RabbitMQ.</summary>
    public static IServiceCollection AddIdentityWorker(this IServiceCollection services, string connectionString,
        Action<IdentityWorkerOptions> configure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        services.AddOptions<IdentityWorkerOptions>()
            .Configure(configure)
            .Validate(options => options.Address is { IsAbsoluteUri: true } uri
                                 && uri.Scheme is "amqp" or "amqps"
                                 && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
                                 && !string.IsNullOrWhiteSpace(options.Username)
                                 && !string.IsNullOrEmpty(options.Password),
                "Invalid Identity broker connection options.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.CatalogOwnerQueue)
                                 && Encoding.UTF8.GetByteCount(options.CatalogOwnerQueue) <= 255
                                 && options.PollInterval > TimeSpan.Zero &&
                                 options.PollInterval <= TimeSpan.FromMinutes(1)
                                 && options.ReconnectDelay > TimeSpan.Zero &&
                                 options.ReconnectDelay <= TimeSpan.FromMinutes(1),
                "Invalid Identity worker polling, reconnect, or routing options.")
            .ValidateOnStart();

        services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
        services.AddSingleton<OwnerBarrierProof>(provider =>
            new OwnerBarrierProof(provider.GetRequiredService<IOptions<IdentityWorkerOptions>>().Value
                .DeactivationProofKey));
        services.AddSingleton<IConnectionFactory>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<IdentityWorkerOptions>>().Value;
            return new ConnectionFactory
            {
                Uri = options.Address!,
                UserName = options.Username,
                Password = options.Password,
                AutomaticRecoveryEnabled = false,
                RequestedConnectionTimeout = TimeSpan.FromSeconds(10),
                ContinuationTimeout = TimeSpan.FromSeconds(10)
            };
        });
        services.AddSingleton<IOutboxTransactionFactory, IdentityLeasedOutbox>();
        services.AddSingleton<IdentityDeactivationService>();
        services.AddSingleton<CatalogBarrierConfirmationHandler>();
        services.AddSingleton(TimeProvider.System);
        services.AddRabbitMqEventConsumers().AddRabbitMqOutboxTransport();
        services.AddSingleton<IdentityDeactivationWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<IdentityDeactivationWorker>());
        services.AddSingleton<IdentitySloMetricsSampler>();
        services.AddHostedService(provider => provider.GetRequiredService<IdentitySloMetricsSampler>());
        return services;
    }
}
