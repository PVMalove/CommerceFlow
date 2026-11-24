namespace ProductsFlow.Kernel.Platform.Security;

/// <summary>
/// Подтверждённый участник операции и его роль.
/// </summary>
/// <param name="Id">Идентификатор записи.</param>
/// <param name="Role">Роль участника, определяющая доступные операции.</param>
public sealed record Actor(Guid Id, ActorRole Role);
