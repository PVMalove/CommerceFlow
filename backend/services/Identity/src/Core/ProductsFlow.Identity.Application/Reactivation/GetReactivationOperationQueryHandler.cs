using CSharpFunctionalExtensions;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.Reactivation;

/// <summary>Обработчик запроса <see cref="GetReactivationOperationQuery"/>.</summary>
/// <param name="store">Порт чтения операций реактивации Identity.</param>
public sealed class GetReactivationOperationQueryHandler(IIdentityReactivationStore store)
    : IQueryHandler<GetReactivationOperationQuery, ReactivationOperationView>
{
    /// <inheritdoc />
    public Task<Result<ReactivationOperationView, DomainError>> Handle(GetReactivationOperationQuery query, CancellationToken cancellationToken) =>
        store.GetReactivationOperationAsync(query.ActorId, query.UserId, query.OperationId, cancellationToken);
}
