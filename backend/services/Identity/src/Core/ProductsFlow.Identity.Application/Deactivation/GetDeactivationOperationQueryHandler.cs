using CSharpFunctionalExtensions;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.Deactivation;

/// <summary>Обработчик запроса <see cref="GetDeactivationOperationQuery"/>.</summary>
/// <param name="store">Порт чтения операций деактивации Identity.</param>
public sealed class GetDeactivationOperationQueryHandler(IIdentityDeactivationStore store)
    : IQueryHandler<GetDeactivationOperationQuery, DeactivationOperationView>
{
    /// <inheritdoc />
    public Task<Result<DeactivationOperationView, DomainError>> Handle(GetDeactivationOperationQuery query, CancellationToken cancellationToken) =>
        store.GetDeactivationOperationAsync(query.ActorId, query.UserId, query.OperationId, cancellationToken);
}
