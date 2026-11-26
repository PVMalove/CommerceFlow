using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.Reactivation;

/// <summary>Запрос чтения статуса долговечной операции согласованной реактивации.</summary>
/// <param name="ActorId">Идентификатор подтверждённого администратора.</param>
/// <param name="UserId">Идентификатор целевого пользователя.</param>
/// <param name="OperationId">Идентификатор операции реактивации.</param>
public sealed record GetReactivationOperationQuery(Guid ActorId, Guid UserId, Guid OperationId)
    : IQuery<ReactivationOperationView>;
