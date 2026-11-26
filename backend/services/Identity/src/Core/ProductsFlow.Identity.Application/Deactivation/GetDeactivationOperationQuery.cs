using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.Deactivation;

/// <summary>Запрос чтения статуса долговечной операции деактивации.</summary>
/// <param name="ActorId">Идентификатор подтверждённого администратора.</param>
/// <param name="UserId">Идентификатор целевого пользователя.</param>
/// <param name="OperationId">Идентификатор операции деактивации.</param>
public sealed record GetDeactivationOperationQuery(Guid ActorId, Guid UserId, Guid OperationId)
    : IQuery<DeactivationOperationView>;
