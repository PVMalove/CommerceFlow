using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Persistence.SqlServer.EntityFramework.Models;

namespace ProductsFlow.Persistence.SqlServer.EntityFramework.Configurations;

/// <summary>
/// Конфигурация EF Core для таблицы <c>dbo.event_store_events</c> в MS SQL Server с проверкой <c>ISJSON</c>.
/// </summary>
public sealed class SqlServerStoredEventRowConfiguration : IEntityTypeConfiguration<SqlServerStoredEventRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<SqlServerStoredEventRow> builder)
    {
        builder.ToTable(
            "event_store_events",
            "dbo",
            table => table.HasCheckConstraint("CK_event_store_events_data_json", "ISJSON([data]) = 1"));
        builder.HasKey(row => new { row.AggregateType, row.AggregateId, row.Version })
            .HasName("PK_event_store_events");
        builder.Property(row => row.AggregateType).HasColumnName("aggregate_type").HasMaxLength(200).IsRequired();
        builder.Property(row => row.AggregateId).HasColumnName("aggregate_id").ValueGeneratedNever();
        builder.Property(row => row.Version).HasColumnName("version").ValueGeneratedNever();
        builder.Property(row => row.EventId).HasColumnName("event_id").ValueGeneratedNever();
        builder.Property(row => row.EventType).HasColumnName("event_type").HasMaxLength(200).IsRequired();
        builder.Property(row => row.Data).HasColumnName("data").HasColumnType("nvarchar(max)").IsRequired();
        builder.Property(row => row.OccurredAt).HasColumnName("occurred_at").IsRequired();
        builder.Property(row => row.ActorId).HasColumnName("actor_id");
        builder.Property(row => row.TraceContext).HasColumnName("trace_context").HasMaxLength(512);
        builder.HasIndex(row => row.EventId).IsUnique().HasDatabaseName("UX_event_store_events_event_id");
        builder.HasOne<SqlServerEventStreamRow>()
            .WithMany()
            .HasForeignKey(row => new { row.AggregateType, row.AggregateId })
            .OnDelete(DeleteBehavior.Restrict);
    }
}
