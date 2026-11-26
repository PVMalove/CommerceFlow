using CSharpFunctionalExtensions;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Identity.Infrastructure.Deactivation;
using ProductsFlow.Identity.Infrastructure.Reactivation;
using ProductsFlow.Identity.Infrastructure.Reconciliation;
using ProductsFlow.Kernel.Domain.Errors;

namespace ProductsFlow.Identity.Infrastructure.Adapters;

/// <summary>Адаптер <see cref="IIdentityDeactivationStore"/> поверх сервисов PostgreSQL деактивации.</summary>
internal sealed class PostgresIdentityDeactivationStore(
    IdentityDeactivationService service,
    IdentityDeactivationOperations operations) : IIdentityDeactivationStore
{
    public Task<Result<Guid, DomainError>> RequestDeactivationAsync(
        Guid userId, Guid actorId, CancellationToken cancellationToken = default) =>
        service.RequestAsync(userId, actorId, cancellationToken);

    public async Task<Result<DeactivationOperationView, DomainError>> GetDeactivationOperationAsync(
        Guid actorId, Guid userId, Guid operationId, CancellationToken cancellationToken = default)
    {
        var result = await operations.ReadAsync(actorId, userId, operationId, cancellationToken);
        if (result.IsFailure)
        {
            return Result.Failure<DeactivationOperationView, DomainError>(result.Error);
        }

        var op = result.Value;
        return Result.Success<DeactivationOperationView, DomainError>(new DeactivationOperationView(
            op.Id, op.UserId, op.RequestedAt, op.CompletedAt, op.CatalogCommittedAt, op.KeycloakRevokedAt, op.KeycloakFailure));
    }
}

/// <summary>Адаптер <see cref="IIdentityReactivationStore"/> поверх сервисов PostgreSQL реактивации.</summary>
internal sealed class PostgresIdentityReactivationStore(
    IdentityReactivationService service,
    IdentityReactivationOperations operations) : IIdentityReactivationStore
{
    public Task<Result<Guid, DomainError>> RequestReactivationAsync(
        Guid userId, Guid actorId, CancellationToken cancellationToken = default) =>
        service.RequestAsync(userId, actorId, cancellationToken);

    public async Task<Result<ReactivationOperationView, DomainError>> GetReactivationOperationAsync(
        Guid actorId, Guid userId, Guid operationId, CancellationToken cancellationToken = default)
    {
        var result = await operations.ReadAsync(actorId, userId, operationId, cancellationToken);
        if (result.IsFailure)
        {
            return Result.Failure<ReactivationOperationView, DomainError>(result.Error);
        }

        var op = result.Value;
        return Result.Success<ReactivationOperationView, DomainError>(new ReactivationOperationView(
            op.Id, op.UserId, op.RequestedAt, op.CompletedAt, op.KeycloakEnabledAt, op.KeycloakFailure));
    }
}

/// <summary>Адаптер <see cref="IIdentityKeycloakLinkStore"/> поверх <see cref="IdentityKeycloakLinkService"/>.</summary>
internal sealed class PostgresIdentityKeycloakLinkStore(IdentityKeycloakLinkService service) : IIdentityKeycloakLinkStore
{
    public async Task<Result<ProvisionKeycloakLinkView, DomainError>> ProvisionLinkAsync(
        Guid userId, string issuer, Guid subject, Guid actorId, string trustedAuthority,
        CancellationToken cancellationToken = default)
    {
        var result = await service.ProvisionAsync(userId, issuer, subject, actorId, trustedAuthority, cancellationToken);
        if (result.IsFailure)
        {
            return Result.Failure<ProvisionKeycloakLinkView, DomainError>(result.Error);
        }

        var value = result.Value;
        return Result.Success<ProvisionKeycloakLinkView, DomainError>(new ProvisionKeycloakLinkView(
            new KeycloakLinkView(value.Link.UserId, value.Link.Issuer, value.Link.Subject, value.Link.CreatedAt, value.Link.VerifiedAt),
            value.ReconciliationId,
            value.Created));
    }

    public async Task<Result<KeycloakLinkView, DomainError>> GetLinkAsync(
        Guid actorId, Guid userId, CancellationToken cancellationToken = default)
    {
        var result = await service.ReadAsync(actorId, userId, cancellationToken);
        if (result.IsFailure)
        {
            return Result.Failure<KeycloakLinkView, DomainError>(result.Error);
        }

        var link = result.Value;
        return Result.Success<KeycloakLinkView, DomainError>(
            new KeycloakLinkView(link.UserId, link.Issuer, link.Subject, link.CreatedAt, link.VerifiedAt));
    }
}

/// <summary>Адаптер <see cref="IIdentityKeycloakReconciliationStore"/> поверх <see cref="IdentityKeycloakReconciliationService"/>.</summary>
internal sealed class PostgresIdentityKeycloakReconciliationStore(
    IdentityKeycloakReconciliationService service) : IIdentityKeycloakReconciliationStore
{
    public Task<Result<Guid, DomainError>> RequestReconciliationAsync(
        Guid userId, Guid actorId, CancellationToken cancellationToken = default) =>
        service.RequestAsync(userId, actorId, cancellationToken);

    public async Task<Result<HistoricalReconciliationBatchView, DomainError>> EnqueueHistoricalDeactivationsAsync(
        Guid actorId, int limit, CancellationToken cancellationToken = default)
    {
        var result = await service.EnqueueHistoricalDeactivationsAsync(actorId, limit, cancellationToken);
        if (result.IsFailure)
        {
            return Result.Failure<HistoricalReconciliationBatchView, DomainError>(result.Error);
        }

        return Result.Success<HistoricalReconciliationBatchView, DomainError>(
            new HistoricalReconciliationBatchView(result.Value.EnqueuedCount, result.Value.ReconciliationIds));
    }

    public async Task<Result<KeycloakReconciliationView, DomainError>> GetReconciliationAsync(
        Guid actorId, Guid userId, Guid reconciliationId, CancellationToken cancellationToken = default)
    {
        var result = await service.ReadAsync(actorId, userId, reconciliationId, cancellationToken);
        if (result.IsFailure)
        {
            return Result.Failure<KeycloakReconciliationView, DomainError>(result.Error);
        }

        var rec = result.Value;
        return Result.Success<KeycloakReconciliationView, DomainError>(new KeycloakReconciliationView(
            rec.Id, rec.UserId, rec.RequestedAt, rec.CompletedAt, rec.Outcome, rec.KeycloakFailure));
    }
}
