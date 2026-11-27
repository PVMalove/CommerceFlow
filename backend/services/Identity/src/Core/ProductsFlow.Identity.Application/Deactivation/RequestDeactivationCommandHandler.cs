using CSharpFunctionalExtensions;
using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.Deactivation;

/// <summary>Обработчик команды <see cref="RequestDeactivationCommand"/>.</summary>
/// <param name="store">Порт долговечной деактивации Identity.</param>
/// <param name="profileCache">Опциональный инвалидатор кэша профиля <c>/api/v1/users/me</c>.</param>
public sealed class RequestDeactivationCommandHandler(
    IIdentityDeactivationStore store,
    IIdentityProfileCacheInvalidator? profileCache = null)
    : ICommandHandler<RequestDeactivationCommand, Guid>
{
    /// <inheritdoc />
    public async Task<Result<Guid, DomainError>> Handle(
        RequestDeactivationCommand command,
        CancellationToken cancellationToken)
    {
        var result = await store.RequestDeactivationAsync(command.UserId, command.ActorId, cancellationToken);
        if (result.IsSuccess)
        {
            profileCache?.Invalidate(command.UserId);
        }

        return result;
    }
}
