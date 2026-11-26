using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using CSharpFunctionalExtensions;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using ProductsFlow.Identity.Application;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Identity.Application.Deactivation;
using ProductsFlow.Identity.Application.Decorators;
using ProductsFlow.Identity.Application.KeycloakLinks;
using ProductsFlow.Identity.Application.Profile;
using ProductsFlow.Identity.Application.Reactivation;
using ProductsFlow.Identity.Application.Reconciliation;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.Tests;

/// <summary>Unit-тесты регистрации CQRS-слоя Identity, 3-слойного конвейера Scrutor, Singleton FluentValidation и всех 10 use cases.</summary>
public sealed class IdentityApplicationTests
{
    private const string Authority = "https://sso.example.test/realms/productsflow";

    /// <summary>Проверяет, что все 10 валидаторов зарегистрированы как Singleton и все обработчики обёрнуты декораторами.</summary>
    [Fact]
    public void AddIdentityApplicationRegistersAllSingletonValidatorsAndDecoratedHandlers()
    {
        var services = new ServiceCollection();
        services.AddIdentityApplication();
        RegisterStubStores(services, new StubStores());

        var validatorDescriptors = services
            .Where(d => d.ServiceType.IsGenericType && d.ServiceType.GetGenericTypeDefinition() == typeof(IValidator<>))
            .ToArray();

        Assert.Equal(10, validatorDescriptors.Length);
        Assert.All(validatorDescriptors, d => Assert.Equal(ServiceLifetime.Singleton, d.Lifetime));

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        var handler = provider.GetRequiredService<ICommandHandler<RequestDeactivationCommand, Guid>>();
        Assert.StartsWith("LoggingCommandHandlerDecorator", handler.GetType().Name, StringComparison.Ordinal);
    }

    /// <summary>Проверяет 3-слойный конвейер (валидация отсекает пустые аргументы до вызова порта и фиксирует метрики).</summary>
    [Fact]
    public async Task ValidationDecoratorRejectsInvalidCommandsAndRecordsMetrics()
    {
        var stores = new StubStores();
        var services = new ServiceCollection();
        services.AddIdentityApplication();
        RegisterStubStores(services, stores);
        using var provider = services.BuildServiceProvider();

        var recorded = new ConcurrentQueue<(string Handler, string Outcome, string ErrorType)>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter.Name == IdentityApplicationMetrics.MeterName && instrument.Name == "identity.cqrs.requests")
                {
                    meterListener.EnableMeasurementEvents(instrument);
                }
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            string? handlerName = null;
            string? outcome = null;
            string? errorType = null;
            foreach (var tag in tags)
            {
                switch (tag.Key)
                {
                    case "handler": handlerName = tag.Value?.ToString(); break;
                    case "outcome": outcome = tag.Value?.ToString(); break;
                    case "error_type": errorType = tag.Value?.ToString(); break;
                }
            }

            if (handlerName is not null)
            {
                recorded.Enqueue((handlerName, outcome ?? string.Empty, errorType ?? string.Empty));
            }
        });
        listener.Start();

        var deactHandler = provider.GetRequiredService<ICommandHandler<RequestDeactivationCommand, Guid>>();
        var invalidDeact = await deactHandler.Handle(new RequestDeactivationCommand(Guid.Empty, Guid.NewGuid()), CancellationToken.None);
        Assert.True(invalidDeact.IsFailure);
        Assert.Equal(ErrorType.Validation, invalidDeact.Error.Type);
        Assert.Equal(0, stores.DeactivationCalls);

        var batchHandler = provider.GetRequiredService<ICommandHandler<EnqueueHistoricalDeactivationsCommand, HistoricalReconciliationBatchView>>();
        var invalidLimit = await batchHandler.Handle(new EnqueueHistoricalDeactivationsCommand(Guid.NewGuid(), 501), CancellationToken.None);
        Assert.True(invalidLimit.IsFailure);
        Assert.Equal(ErrorType.Validation, invalidLimit.Error.Type);

        var linkHandler = provider.GetRequiredService<ICommandHandler<ProvisionKeycloakLinkCommand, ProvisionKeycloakLinkView>>();
        var untrustedIssuer = await linkHandler.Handle(
            new ProvisionKeycloakLinkCommand(Guid.NewGuid(), "https://evil.test/realms/x", Guid.NewGuid(), Guid.NewGuid(), Authority),
            CancellationToken.None);
        Assert.True(untrustedIssuer.IsFailure);
        Assert.Equal(ErrorType.Validation, untrustedIssuer.Error.Type);

        Assert.Contains(recorded, item =>
            item.Handler == nameof(RequestDeactivationCommand)
            && item.Outcome == "failure"
            && item.ErrorType == nameof(ErrorType.Validation));
    }

    /// <summary>Проверяет успешное выполнение всех 10 CQRS-команд и запросов через декораторный конвейер.</summary>
    [Fact]
    public async Task AllTenCqrsUseCasesExecuteSuccessfully()
    {
        var stores = new StubStores();
        var services = new ServiceCollection();
        services.AddIdentityApplication();
        RegisterStubStores(services, stores);
        using var provider = services.BuildServiceProvider();

        var actorId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var subject = Guid.NewGuid();

        var deactId = (await provider.GetRequiredService<ICommandHandler<RequestDeactivationCommand, Guid>>()
            .Handle(new RequestDeactivationCommand(userId, actorId), CancellationToken.None)).Value;
        var deactOp = (await provider.GetRequiredService<IQueryHandler<GetDeactivationOperationQuery, DeactivationOperationView>>()
            .Handle(new GetDeactivationOperationQuery(actorId, userId, deactId), CancellationToken.None)).Value;
        Assert.Equal(deactId, deactOp.Id);

        var reactId = (await provider.GetRequiredService<ICommandHandler<RequestReactivationCommand, Guid>>()
            .Handle(new RequestReactivationCommand(userId, actorId), CancellationToken.None)).Value;
        var reactOp = (await provider.GetRequiredService<IQueryHandler<GetReactivationOperationQuery, ReactivationOperationView>>()
            .Handle(new GetReactivationOperationQuery(actorId, userId, reactId), CancellationToken.None)).Value;
        Assert.Equal(reactId, reactOp.Id);

        var provisioned = (await provider.GetRequiredService<ICommandHandler<ProvisionKeycloakLinkCommand, ProvisionKeycloakLinkView>>()
            .Handle(new ProvisionKeycloakLinkCommand(userId, Authority, subject, actorId, Authority), CancellationToken.None)).Value;
        Assert.True(provisioned.Created);
        var link = (await provider.GetRequiredService<IQueryHandler<GetKeycloakLinkQuery, KeycloakLinkView>>()
            .Handle(new GetKeycloakLinkQuery(actorId, userId), CancellationToken.None)).Value;
        Assert.Equal(subject, link.Subject);

        var recId = (await provider.GetRequiredService<ICommandHandler<RequestKeycloakReconciliationCommand, Guid>>()
            .Handle(new RequestKeycloakReconciliationCommand(userId, actorId), CancellationToken.None)).Value;
        var rec = (await provider.GetRequiredService<IQueryHandler<GetKeycloakReconciliationQuery, KeycloakReconciliationView>>()
            .Handle(new GetKeycloakReconciliationQuery(actorId, userId, recId), CancellationToken.None)).Value;
        Assert.Equal(recId, rec.Id);

        var batch = (await provider.GetRequiredService<ICommandHandler<EnqueueHistoricalDeactivationsCommand, HistoricalReconciliationBatchView>>()
            .Handle(new EnqueueHistoricalDeactivationsCommand(actorId, 50), CancellationToken.None)).Value;
        Assert.Equal(1, batch.EnqueuedCount);

        var profile = (await provider.GetRequiredService<IQueryHandler<GetCurrentUserProfileQuery, UserProfileView>>()
            .Handle(new GetCurrentUserProfileQuery(userId), CancellationToken.None)).Value;
        Assert.Equal(userId, profile.Id);
        Assert.Equal("user", profile.Role);
        Assert.True(profile.IsActive);
    }

    private static void RegisterStubStores(IServiceCollection services, StubStores stores)
    {
        services.AddSingleton<IIdentityDeactivationStore>(stores);
        services.AddSingleton<IIdentityReactivationStore>(stores);
        services.AddSingleton<IIdentityKeycloakLinkStore>(stores);
        services.AddSingleton<IIdentityKeycloakReconciliationStore>(stores);
        services.AddSingleton<IIdentityProfileReader>(stores);
    }

    private sealed class StubStores :
        IIdentityDeactivationStore,
        IIdentityReactivationStore,
        IIdentityKeycloakLinkStore,
        IIdentityKeycloakReconciliationStore,
        IIdentityProfileReader
    {
        private readonly Dictionary<Guid, KeycloakLinkView> links = [];

        public int DeactivationCalls { get; private set; }

        public Task<Result<Guid, DomainError>> RequestDeactivationAsync(Guid userId, Guid actorId, CancellationToken cancellationToken = default)
        {
            DeactivationCalls++;
            return Task.FromResult(Result.Success<Guid, DomainError>(Guid.NewGuid()));
        }

        public Task<Result<DeactivationOperationView, DomainError>> GetDeactivationOperationAsync(
            Guid actorId, Guid userId, Guid operationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<DeactivationOperationView, DomainError>(
                new DeactivationOperationView(operationId, userId, DateTimeOffset.UtcNow, null, null, null, null)));

        public Task<Result<Guid, DomainError>> RequestReactivationAsync(Guid userId, Guid actorId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<Guid, DomainError>(Guid.NewGuid()));

        public Task<Result<ReactivationOperationView, DomainError>> GetReactivationOperationAsync(
            Guid actorId, Guid userId, Guid operationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<ReactivationOperationView, DomainError>(
                new ReactivationOperationView(operationId, userId, DateTimeOffset.UtcNow, null, null, null)));

        public Task<Result<ProvisionKeycloakLinkView, DomainError>> ProvisionLinkAsync(
            Guid userId, string issuer, Guid subject, Guid actorId, string trustedAuthority, CancellationToken cancellationToken = default)
        {
            var view = new KeycloakLinkView(userId, issuer, subject, DateTimeOffset.UtcNow, null);
            this.links[userId] = view;
            return Task.FromResult(Result.Success<ProvisionKeycloakLinkView, DomainError>(
                new ProvisionKeycloakLinkView(view, Guid.NewGuid(), Created: true)));
        }

        public Task<Result<KeycloakLinkView, DomainError>> GetLinkAsync(Guid actorId, Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(this.links.TryGetValue(userId, out var link)
                ? Result.Success<KeycloakLinkView, DomainError>(link)
                : Result.Failure<KeycloakLinkView, DomainError>(DomainError.NotFound("keycloak_link_not_found", "Not found")));

        public Task<Result<Guid, DomainError>> RequestReconciliationAsync(Guid userId, Guid actorId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<Guid, DomainError>(Guid.NewGuid()));

        public Task<Result<HistoricalReconciliationBatchView, DomainError>> EnqueueHistoricalDeactivationsAsync(
            Guid actorId, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<HistoricalReconciliationBatchView, DomainError>(
                new HistoricalReconciliationBatchView(1, [Guid.NewGuid()])));

        public Task<Result<KeycloakReconciliationView, DomainError>> GetReconciliationAsync(
            Guid actorId, Guid userId, Guid reconciliationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<KeycloakReconciliationView, DomainError>(
                new KeycloakReconciliationView(reconciliationId, userId, DateTimeOffset.UtcNow, null, null, null)));

        public Task<Result<UserProfileView, DomainError>> GetProfileAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Success<UserProfileView, DomainError>(new UserProfileView(userId, "user", true)));
    }
}
