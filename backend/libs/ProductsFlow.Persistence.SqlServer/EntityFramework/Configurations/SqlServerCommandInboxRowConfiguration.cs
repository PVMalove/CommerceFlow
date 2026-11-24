using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Persistence.SqlServer.EntityFramework.Models;

namespace ProductsFlow.Persistence.SqlServer.EntityFramework.Configurations;

/// <summary>
/// Конфигурация EF Core для таблицы <c>dbo.command_inbox</c> в MS SQL Server.
/// </summary>
public sealed class SqlServerCommandInboxRowConfiguration : IEntityTypeConfiguration<SqlServerCommandInboxRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<SqlServerCommandInboxRow> builder)
    {
        builder.ToTable("command_inbox", "dbo");
        builder.HasKey(row => new { row.MessageId, row.Consumer }).HasName("PK_command_inbox");
        builder.Property(row => row.MessageId).HasColumnName("message_id").HasMaxLength(200).IsRequired();
        builder.Property(row => row.Consumer).HasColumnName("consumer").HasMaxLength(200).IsRequired();
        builder.Property(row => row.ProcessedAt).HasColumnName("processed_at").IsRequired();
    }
}
