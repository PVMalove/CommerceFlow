using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Identity.Application.Deactivation;
using ProductsFlow.Identity.Application.Decorators;
using ProductsFlow.Identity.Application.KeycloakLinks;
using ProductsFlow.Identity.Application.Profile;
using ProductsFlow.Identity.Application.Reactivation;
using ProductsFlow.Identity.Application.Reconciliation;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application;

/// <summary>
/// Модульная регистрация прикладного CQRS-слоя микросервиса Identity без <c>MediatR</c>
/// с 3-слойным конвейером декораторов <c>Scrutor</c> (<c>Logging → Metrics → Validation → Handler</c>)
/// и <c>Singleton</c>-валидаторами <c>FluentValidation</c>.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует все 10 прикладных CQRS-сценариев Identity (деактивация, реактивация, привязки Keycloak, сверки, профиль)
    /// и оборачивает их в 3-слойный конвейер декораторов.
    /// </summary>
    /// <param name="services">Контейнер зависимостей приложения.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddIdentityApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddLogging();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IdentityApplicationMetrics>();

        if (!services.Any(descriptor => descriptor.ImplementationType == typeof(RequestDeactivationCommandValidator)))
        {
            services.Scan(scan => scan
                .FromAssemblies(typeof(Inject).Assembly)
                .AddClasses(classes => classes.AssignableTo(typeof(IValidator<>)), publicOnly: false)
                .AsImplementedInterfaces()
                .WithSingletonLifetime());
        }

        services.AddTransient<ICommandHandler<RequestDeactivationCommand, Guid>, RequestDeactivationCommandHandler>();
        services.AddTransient<IQueryHandler<GetDeactivationOperationQuery, DeactivationOperationView>, GetDeactivationOperationQueryHandler>();
        services.AddTransient<ICommandHandler<RequestReactivationCommand, Guid>, RequestReactivationCommandHandler>();
        services.AddTransient<IQueryHandler<GetReactivationOperationQuery, ReactivationOperationView>, GetReactivationOperationQueryHandler>();
        services.AddTransient<ICommandHandler<ProvisionKeycloakLinkCommand, ProvisionKeycloakLinkView>, ProvisionKeycloakLinkCommandHandler>();
        services.AddTransient<IQueryHandler<GetKeycloakLinkQuery, KeycloakLinkView>, GetKeycloakLinkQueryHandler>();
        services.AddTransient<ICommandHandler<RequestKeycloakReconciliationCommand, Guid>, RequestKeycloakReconciliationCommandHandler>();
        services.AddTransient<ICommandHandler<EnqueueHistoricalDeactivationsCommand, HistoricalReconciliationBatchView>, EnqueueHistoricalDeactivationsCommandHandler>();
        services.AddTransient<IQueryHandler<GetKeycloakReconciliationQuery, KeycloakReconciliationView>, GetKeycloakReconciliationQueryHandler>();
        services.AddTransient<IQueryHandler<GetCurrentUserProfileQuery, UserProfileView>, GetCurrentUserProfileQueryHandler>();

        DecorateCommand<RequestDeactivationCommand, Guid>(services);
        DecorateQuery<GetDeactivationOperationQuery, DeactivationOperationView>(services);
        DecorateCommand<RequestReactivationCommand, Guid>(services);
        DecorateQuery<GetReactivationOperationQuery, ReactivationOperationView>(services);
        DecorateCommand<ProvisionKeycloakLinkCommand, ProvisionKeycloakLinkView>(services);
        DecorateQuery<GetKeycloakLinkQuery, KeycloakLinkView>(services);
        DecorateCommand<RequestKeycloakReconciliationCommand, Guid>(services);
        DecorateCommand<EnqueueHistoricalDeactivationsCommand, HistoricalReconciliationBatchView>(services);
        DecorateQuery<GetKeycloakReconciliationQuery, KeycloakReconciliationView>(services);
        DecorateQuery<GetCurrentUserProfileQuery, UserProfileView>(services);

        return services;
    }

    private static void DecorateCommand<TCommand, TResponse>(IServiceCollection services)
        where TCommand : ICommand<TResponse>
    {
        services.Decorate<ICommandHandler<TCommand, TResponse>, ValidationCommandHandlerDecorator<TCommand, TResponse>>();
        services.Decorate<ICommandHandler<TCommand, TResponse>, MetricsCommandHandlerDecorator<TCommand, TResponse>>();
        services.Decorate<ICommandHandler<TCommand, TResponse>, LoggingCommandHandlerDecorator<TCommand, TResponse>>();
    }

    private static void DecorateQuery<TQuery, TResponse>(IServiceCollection services)
        where TQuery : IQuery<TResponse>
    {
        services.Decorate<IQueryHandler<TQuery, TResponse>, ValidationQueryHandlerDecorator<TQuery, TResponse>>();
        services.Decorate<IQueryHandler<TQuery, TResponse>, MetricsQueryHandlerDecorator<TQuery, TResponse>>();
        services.Decorate<IQueryHandler<TQuery, TResponse>, LoggingQueryHandlerDecorator<TQuery, TResponse>>();
    }
}
