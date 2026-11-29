using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Identity.Infrastructure.Adapters;
using ProductsFlow.Identity.Infrastructure.Deactivation;
using ProductsFlow.Identity.Infrastructure.Observability;
using ProductsFlow.Identity.Infrastructure.Outbox;
using ProductsFlow.Identity.Infrastructure.Profile;
using ProductsFlow.Identity.Infrastructure.Reactivation;
using ProductsFlow.Identity.Infrastructure.Reconciliation;
using ProductsFlow.Kernel.Platform.Outbox;

namespace ProductsFlow.Identity.Infrastructure;

/// <summary>
/// Модульная регистрация инфраструктурных сервисов, портов <c>Identity.Application</c>,
/// outbox и фоновых задач Keycloak в DI-контейнере.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует PostgreSQL-реализации портов прикладного слоя Identity для HTTP API
    /// и фоновый сборщик SLO-метрик <see cref="IdentitySloMetricsSampler"/>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddIdentityInfrastructure(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IdentityDeactivationService>();
        services.TryAddSingleton<IdentityDeactivationOperations>();
        services.TryAddSingleton<IdentityReactivationService>();
        services.TryAddSingleton<IdentityReactivationOperations>();
        services.TryAddSingleton<IdentityKeycloakLinkService>();
        services.TryAddSingleton<IdentityKeycloakReconciliationService>();
        services.TryAddSingleton(provider => new PostgresIdentityProfileReader(
            provider.GetRequiredService<ProductsFlow.Identity.Persistence.Postgres.IdentityReadOnlyDataSource>()));
        services.TryAddSingleton<PostgresIdentityProfileInvalidationPublisher>();
        services.TryAddSingleton<IIdentityProfileInvalidationPublisher>(provider =>
            provider.GetRequiredService<PostgresIdentityProfileInvalidationPublisher>());
        services.TryAddSingleton<CachedIdentityProfileReader>(provider => new CachedIdentityProfileReader(
            provider.GetRequiredService<PostgresIdentityProfileReader>(),
            provider.GetRequiredService<TimeProvider>(),
            invalidationPublisher: provider.GetService<IIdentityProfileInvalidationPublisher>()));
        services.TryAddSingleton<PostgresIdentityProfileInvalidationListener>();

        services.TryAddSingleton<IIdentityDeactivationStore, PostgresIdentityDeactivationStore>();
        services.TryAddSingleton<IIdentityReactivationStore, PostgresIdentityReactivationStore>();
        services.TryAddSingleton<IIdentityKeycloakLinkStore, PostgresIdentityKeycloakLinkStore>();
        services.TryAddSingleton<IIdentityKeycloakReconciliationStore, PostgresIdentityKeycloakReconciliationStore>();
        services.TryAddSingleton<IIdentityProfileReader>(provider => provider.GetRequiredService<CachedIdentityProfileReader>());
        services.TryAddSingleton<IIdentityProfileCacheInvalidator>(provider => provider.GetRequiredService<CachedIdentityProfileReader>());

        services.TryAddSingleton<IdentitySloMetricsSampler>();
        services.AddHostedService(provider => provider.GetRequiredService<IdentitySloMetricsSampler>());
        services.AddHostedService(provider => provider.GetRequiredService<PostgresIdentityProfileInvalidationPublisher>());
        services.AddHostedService(provider => provider.GetRequiredService<PostgresIdentityProfileInvalidationListener>());
        return services;
    }

    /// <summary>
    /// Регистрирует компоненты PostgreSQL Outbox, подтверждения барьера Catalog и SLO-метрик для <c>Host.OutboxWorker</c>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddIdentityOutboxInfrastructure(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IOutboxTransactionFactory, IdentityLeasedOutbox>();
        services.TryAddSingleton<IdentityDeactivationService>();
        services.TryAddSingleton<CatalogBarrierConfirmationHandler>();
        services.TryAddSingleton<IdentitySloMetricsSampler>();
        services.AddHostedService(provider => provider.GetRequiredService<IdentitySloMetricsSampler>());
        return services;
    }

    /// <summary>
    /// Регистрирует долговечные очереди фоновых задач Keycloak (отзыв, реактивация, сверка)
    /// и SLO-метрики для <c>Host.KeycloakWorker</c>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddIdentityKeycloakJobs(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<KeycloakRevocationJobs>();
        services.TryAddSingleton<KeycloakReactivationJobs>();
        services.TryAddSingleton<KeycloakReconciliationJobs>();
        services.TryAddSingleton<IdentitySloMetricsSampler>();
        services.AddHostedService(provider => provider.GetRequiredService<IdentitySloMetricsSampler>());
        return services;
    }
}
