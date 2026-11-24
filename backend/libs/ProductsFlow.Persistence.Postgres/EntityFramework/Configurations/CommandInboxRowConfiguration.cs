using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Persistence.Postgres.EntityFramework.Models;

namespace ProductsFlow.Persistence.Postgres.EntityFramework.Configurations;

/// <summary>
/// Сопоставляет записи обработанных команд с таблицей <c>inbox_messages</c>.
/// </summary>
internal sealed class CommandInboxRowConfiguration : IEntityTypeConfiguration<CommandInboxRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<CommandInboxRow> builder)
    {
        builder.ToTable("inbox_messages");
        builder.HasKey(row => row.CommandId).HasName("inbox_messages_pkey");
        builder.Property(row => row.CommandId).HasColumnName("command_id");
        builder.Property(row => row.CommandType).HasColumnName("command_type");
        builder.Property(row => row.CausationId).HasColumnName("causation_id");
        builder.Property(row => row.CorrelationId).HasColumnName("correlation_id");
        builder.Property(row => row.TraceContext).HasColumnName("trace_context");
    }
}
