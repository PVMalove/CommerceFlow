using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Persistence.SqlServer.EntityFramework.Models;

namespace ProductsFlow.Persistence.SqlServer.EntityFramework.Configurations;

/// <summary>
/// Конфигурация EF Core для таблицы <c>dbo.outbox_messages</c> в MS SQL Server с фильтрованным индексом
/// для быстрого захвата неопубликованных сообщений через <c>WITH (UPDLOCK, READPAST, ROWLOCK)</c>.
/// </summary>
public sealed class SqlServerEventOutboxRowConfiguration : IEntityTypeConfiguration<SqlServerEventOutboxRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<SqlServerEventOutboxRow> builder)
    {
        builder.ToTable(
            "outbox_messages",
            "dbo",
            table => table.HasCheckConstraint("CK_outbox_messages_payload_json", "ISJSON([payload]) = 1"));
        builder.HasKey(row => row.Id).HasName("PK_outbox_messages");
        builder.Property(row => row.Id).HasColumnName("id").UseIdentityColumn();
        builder.Property(row => row.AggregateType).HasColumnName("aggregate_type").HasMaxLength(200).IsRequired();
        builder.Property(row => row.AggregateId).HasColumnName("aggregate_id").IsRequired();
        builder.Property(row => row.EventType).HasColumnName("event_type").HasMaxLength(200).IsRequired();
        builder.Property(row => row.Payload).HasColumnName("payload").HasColumnType("nvarchar(max)").IsRequired();
        builder.Property(row => row.OccurredAt).HasColumnName("occurred_at").IsRequired();
        builder.Property(row => row.PublishedAt).HasColumnName("published_at");
        builder.Property(row => row.Attempts).HasColumnName("attempts").HasDefaultValue(0).IsRequired();
        builder.Property(row => row.NextAttemptAt).HasColumnName("next_attempt_at");
        builder.Property(row => row.LeaseId).HasColumnName("lease_id");
        builder.Property(row => row.TraceContext).HasColumnName("trace_context").HasMaxLength(512);

        // Фильтрованный индекс ускоряет polling воркера Outbox, исключая уже опубликованные строки из B-Tree.
        builder.HasIndex(row => new { row.NextAttemptAt, row.Id })
            .HasDatabaseName("IX_outbox_messages_unpublished")
            .HasFilter("[published_at] IS NULL");

        // Фильтрованный индекс для lock-free пакетной очистки (DELETE TOP (@batchSize) ... WHERE published_at < @olderThan).
        builder.HasIndex(row => new { row.PublishedAt, row.Id })
            .HasDatabaseName("IX_outbox_messages_published_retention")
            .HasFilter("[published_at] IS NOT NULL");

        // Фильтрованный индекс для O(1) подсчёта возраста самого старого неопубликованного сообщения.
        builder.HasIndex(row => row.OccurredAt)
            .HasDatabaseName("IX_outbox_messages_unpublished_age")
            .HasFilter("[published_at] IS NULL");
    }
}
