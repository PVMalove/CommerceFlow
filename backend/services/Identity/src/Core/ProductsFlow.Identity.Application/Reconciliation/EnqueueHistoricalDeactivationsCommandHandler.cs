using CSharpFunctionalExtensions;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.Reconciliation;

/// <summary>Обработчик команды <see cref="EnqueueHistoricalDeactivationsCommand"/>.</summary>
/// <param name="store">Порт операций сверки Keycloak.</param>
public sealed class EnqueueHistoricalDeactivationsCommandHandler(IIdentityKeycloakReconciliationStore store)
    : ICommandHandler<EnqueueHistoricalDeactivationsCommand, HistoricalReconciliationBatchView>
{
    /// <inheritdoc />
    public Task<Result<HistoricalReconciliationBatchView, DomainError>> Handle(
        EnqueueHistoricalDeactivationsCommand command, CancellationToken cancellationToken) =>
        store.EnqueueHistoricalDeactivationsAsync(command.ActorId, command.Limit, cancellationToken);
}
