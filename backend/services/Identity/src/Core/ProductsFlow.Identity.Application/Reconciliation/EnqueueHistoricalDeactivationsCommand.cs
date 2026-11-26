using ProductsFlow.Identity.Application.Abstractions;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Identity.Application.Reconciliation;

/// <summary>Команда пакетной постановки сверок для исторических деактиваций.</summary>
/// <param name="ActorId">Идентификатор подтверждённого администратора.</param>
/// <param name="Limit">Максимальный размер пакета (1..500).</param>
public sealed record EnqueueHistoricalDeactivationsCommand(Guid ActorId, int Limit = 100)
    : ICommand<HistoricalReconciliationBatchView>;
