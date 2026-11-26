using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.Reconciliation;

/// <summary>Команда запуска одиночной административной сверки привязки и статуса Keycloak.</summary>
/// <param name="UserId">Идентификатор доменного пользователя.</param>
/// <param name="ActorId">Идентификатор подтверждённого администратора.</param>
public sealed record RequestKeycloakReconciliationCommand(Guid UserId, Guid ActorId) : ICommand<Guid>;
