using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Identity.Infrastructure.Deactivation;
using ProductsFlow.Identity.Infrastructure.Keycloak;
using ProductsFlow.Identity.Infrastructure.Reactivation;
using ProductsFlow.Identity.Infrastructure.Reconciliation;

namespace ProductsFlow.Identity.Host.Worker;

/// <summary>Включает фоновую административную обработку Keycloak (отзыв, реактивация и сверка).</summary>
public static class KeycloakRevocationRegistration
{
    /// <summary>Подключает отзыв, реактивацию и сверку с доверенным HTTPS realm и отдельным конфиденциальным клиентом.</summary>
    public static IServiceCollection AddIdentityKeycloakRevocation(this IServiceCollection services,
        Action<KeycloakRevocationOptions> configure)
    {
        services.AddOptions<KeycloakRevocationOptions>().Configure(configure);
        services.AddHttpClient("IdentityKeycloakAdmin", client =>
            {
                client.Timeout = TimeSpan.FromSeconds(5);
                client.MaxResponseContentBufferSize = 128 * 1024;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2)
            })
            .RemoveAllLoggers();
        services.AddSingleton<IKeycloakAccountRevoker>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<KeycloakRevocationOptions>>().Value;
            if (!IsRealmAuthority(options.Authority) || string.IsNullOrWhiteSpace(options.RevocationClientId)
                                                     || string.IsNullOrWhiteSpace(options.RevocationClientSecret))
            {
                return new UnconfiguredRevoker();
            }

            return new KeycloakAccountRevoker(provider.GetRequiredService<IHttpClientFactory>()
                .CreateClient("IdentityKeycloakAdmin"), options);
        });
        services.AddSingleton<IKeycloakAccountActivator>(provider =>
            (IKeycloakAccountActivator)provider.GetRequiredService<IKeycloakAccountRevoker>());
        services.AddSingleton<IKeycloakAccountInspector>(provider =>
            (IKeycloakAccountInspector)provider.GetRequiredService<IKeycloakAccountRevoker>());
        services.AddSingleton<KeycloakRevocationJobs>();
        services.AddSingleton<KeycloakReactivationJobs>();
        services.AddSingleton<KeycloakReconciliationJobs>();
        services.AddHostedService<KeycloakRevocationWorker>();
        return services;
    }

    private static bool IsRealmAuthority(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var authority)
            || authority.Scheme != Uri.UriSchemeHttps || authority.UserInfo.Length != 0
            || authority.Query.Length != 0 || authority.Fragment.Length != 0
            || !string.Equals(authority.AbsoluteUri, value, StringComparison.Ordinal))
        {
            return false;
        }

        var realm = authority.AbsolutePath.LastIndexOf("/realms/", StringComparison.Ordinal);
        if (realm < 0)
        {
            return false;
        }

        var name = authority.AbsolutePath.AsSpan(realm + "/realms/".Length);
        return !name.IsEmpty && !name.Contains('/') && !name.Contains('%');
    }

    // Keep the Catalog outbox and confirmation consumer available without safe Keycloak credentials.
    private sealed class UnconfiguredRevoker : IKeycloakAccountRevoker, IKeycloakAccountActivator,
        IKeycloakAccountInspector
    {
        public Task<KeycloakRevocationFailure?> RevokeAsync(string issuer, Guid subject, Guid userId,
            CancellationToken cancellationToken) =>
            Task.FromResult<KeycloakRevocationFailure?>(KeycloakRevocationFailure.AccessDenied);

        public Task<KeycloakRevocationFailure?> EnableAsync(string issuer, Guid subject, Guid userId,
            CancellationToken cancellationToken) =>
            Task.FromResult<KeycloakRevocationFailure?>(KeycloakRevocationFailure.AccessDenied);

        public Task<(KeycloakProfileInspection? Profile, KeycloakRevocationFailure? Failure)> InspectAsync(
            string issuer, Guid subject, Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<(KeycloakProfileInspection?, KeycloakRevocationFailure?)>((null,
                KeycloakRevocationFailure.AccessDenied));
    }
}

internal sealed partial class KeycloakRevocationWorker(
    KeycloakRevocationJobs revocations,
    KeycloakReactivationJobs reactivations,
    KeycloakReconciliationJobs reconciliations,
    TimeProvider clock,
    ILogger<KeycloakRevocationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromSeconds(1);
            try
            {
                // Prioritize security revocations ahead of reactivations and background reconciliations.
                if (await revocations.RunOnceAsync(stoppingToken)
                    || await reactivations.RunOnceAsync(stoppingToken)
                    || await reconciliations.RunOnceAsync(stoppingToken))
                {
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                LogFailure(logger, exception.GetType().Name);
                delay = TimeSpan.FromSeconds(5);
            }

            await Task.Delay(delay, clock, stoppingToken);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Keycloak lifecycle worker failed ({ErrorType})")]
    private static partial void LogFailure(ILogger logger, string errorType);
}
