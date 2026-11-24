using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Persistence.SqlServer.EntityFramework.Models;

namespace ProductsFlow.Persistence.SqlServer.EntityFramework.Configurations;

/// <summary>
/// Конфигурация EF Core для таблицы <c>dbo.event_streams</c> в MS SQL Server.
/// </summary>
public sealed class SqlServerEventStreamRowConfiguration : IEntityTypeConfiguration<SqlServerEventStreamRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<SqlServerEventStreamRow> builder)
    {
        builder.ToTable("event_streams", "dbo");
        builder.HasKey(row => new { row.AggregateType, row.AggregateId })
            .HasName("PK_event_streams");
        builder.Property(row => row.AggregateType).HasColumnName("aggregate_type").HasMaxLength(200).IsRequired();
        builder.Property(row => row.AggregateId).HasColumnName("aggregate_id").ValueGeneratedNever();
        builder.Property(row => row.Version).HasColumnName("version").IsRequired();
    }
}
