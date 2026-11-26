using CSharpFunctionalExtensions;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.Reactivation;

/// <summary>Обработчик команды <see cref="RequestReactivationCommand"/>.</summary>
/// <param name="store">Порт долговечной реактивации Identity.</param>
public sealed class RequestReactivationCommandHandler(IIdentityReactivationStore store)
    : ICommandHandler<RequestReactivationCommand, Guid>
{
    /// <inheritdoc />
    public Task<Result<Guid, DomainError>> Handle(RequestReactivationCommand command, CancellationToken cancellationToken) =>
        store.RequestReactivationAsync(command.UserId, command.ActorId, cancellationToken);
}
