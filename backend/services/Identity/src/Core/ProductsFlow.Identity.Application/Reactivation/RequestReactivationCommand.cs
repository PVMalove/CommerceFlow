using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.Reactivation;

/// <summary>Команда запуска согласованной реактивации учётной записи пользователя.</summary>
/// <param name="UserId">Идентификатор целевого пользователя.</param>
/// <param name="ActorId">Идентификатор подтверждённого администратора.</param>
public sealed record RequestReactivationCommand(Guid UserId, Guid ActorId) : ICommand<Guid>;
