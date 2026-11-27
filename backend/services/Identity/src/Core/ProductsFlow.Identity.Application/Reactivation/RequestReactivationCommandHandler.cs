using CSharpFunctionalExtensions;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.Reactivation;

/// <summary>Обработчик команды <see cref="RequestReactivationCommand"/>.</summary>
/// <param name="store">Порт долговечной реактивации Identity.</param>
/// <param name="profileCache">Опциональный инвалидатор кэша профиля <c>/api/v1/users/me</c>.</param>
public sealed class RequestReactivationCommandHandler(
    IIdentityReactivationStore store,
    IIdentityProfileCacheInvalidator? profileCache = null)
    : ICommandHandler<RequestReactivationCommand, Guid>
{
    /// <inheritdoc />
    public async Task<Result<Guid, DomainError>> Handle(
        RequestReactivationCommand command,
        CancellationToken cancellationToken)
    {
        var result = await store.RequestReactivationAsync(command.UserId, command.ActorId, cancellationToken);
        if (result.IsSuccess)
        {
            profileCache?.Invalidate(command.UserId);
        }

        return result;
    }
}
