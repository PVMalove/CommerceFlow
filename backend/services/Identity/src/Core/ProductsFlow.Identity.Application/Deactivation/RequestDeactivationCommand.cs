using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.Deactivation;

/// <summary>Команда запуска двухфазной деактивации учётной записи пользователя.</summary>
/// <param name="UserId">Идентификатор целевого пользователя.</param>
/// <param name="ActorId">Идентификатор подтверждённого администратора.</param>
public sealed record RequestDeactivationCommand(Guid UserId, Guid ActorId) : ICommand<Guid>;
