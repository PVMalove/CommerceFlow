using CSharpFunctionalExtensions;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.Deactivation;

/// <summary>Обработчик команды <see cref="RequestDeactivationCommand"/>.</summary>
/// <param name="store">Порт долговечной деактивации Identity.</param>
public sealed class RequestDeactivationCommandHandler(IIdentityDeactivationStore store)
    : ICommandHandler<RequestDeactivationCommand, Guid>
{
    /// <inheritdoc />
    public Task<Result<Guid, DomainError>> Handle(RequestDeactivationCommand command, CancellationToken cancellationToken) =>
        store.RequestDeactivationAsync(command.UserId, command.ActorId, cancellationToken);
}
