using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ProductsFlow.Order.Sagas.Persistence;

/// <summary>
/// Сопоставляет состояние саги с таблицей PostgreSQL; CorrelationId является первичным ключом.
/// </summary>
public sealed class OrderSagaMap : SagaClassMap<OrderSagaState>
{
    /// <inheritdoc />
    protected override void Configure(EntityTypeBuilder<OrderSagaState> entity, ModelBuilder model)
    {
        entity.ToTable("order_saga_states", "order_saga");
        entity.Property(state => state.CorrelationId).ValueGeneratedNever();
        entity.Property(state => state.CurrentState).HasMaxLength(64);
        entity.Property(state => state.LinesJson).HasColumnType("jsonb");
        entity.HasIndex(state => new { state.IsTerminal, state.TimeoutDispatched, state.DeadlineUtc });
    }
}
