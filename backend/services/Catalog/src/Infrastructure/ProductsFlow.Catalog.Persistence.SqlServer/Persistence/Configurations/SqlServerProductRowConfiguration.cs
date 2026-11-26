using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Catalog.Persistence.SqlServer.Persistence.Models;

namespace ProductsFlow.Catalog.Persistence.SqlServer.Persistence.Configurations;

/// <summary>
/// Конфигурация таблиц Catalog в MS SQL Server (<c>products</c>, <c>product_images</c>, <c>product_audit</c>,
/// <c>owner_read_model</c>, <c>processed_messages</c>, <c>search_owner_state</c>).
/// </summary>
internal sealed class SqlServerProductRowConfiguration : IEntityTypeConfiguration<SqlServerProductRow>
{
    public void Configure(EntityTypeBuilder<SqlServerProductRow> builder)
    {
        builder.ToTable("products", "dbo");
        builder.HasKey(row => row.Id).HasName("PK_products");
        builder.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(row => row.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
        builder.Property(row => row.Description).HasColumnName("description").HasColumnType("nvarchar(max)")
            .IsRequired();
        builder.Property(row => row.Price).HasColumnName("price").HasColumnType("decimal(18,2)").IsRequired();
        builder.Property(row => row.Category).HasColumnName("category").HasMaxLength(200).IsRequired();
        builder.Property(row => row.UserId).HasColumnName("user_id").IsRequired();
        builder.Property(row => row.IsActive).HasColumnName("is_active").IsRequired();
        builder.Property(row => row.SearchRevision).HasColumnName("search_revision").IsRequired();
        builder.Property(row => row.CreatedAt).HasColumnName("created_at").IsRequired();

        // Индексы для keyset-пагинации без сортировки в памяти (tempdb spill).
        builder.HasIndex(row => new { row.IsActive, row.CreatedAt, row.Id })
            .HasDatabaseName("IX_products_active_created_id")
            .HasFilter("[is_active] = 1");
        builder.HasIndex(row => new { row.IsActive, row.Price, row.Id })
            .HasDatabaseName("IX_products_active_price_id")
            .HasFilter("[is_active] = 1");
        builder.HasIndex(row => new { row.Category, row.Price, row.Id })
            .HasDatabaseName("IX_products_category_price_id")
            .HasFilter("[is_active] = 1");
        builder.HasIndex(row => row.UserId).HasDatabaseName("IX_products_user_id");
    }
}

internal sealed class SqlServerProductImageRowConfiguration : IEntityTypeConfiguration<SqlServerProductImageRow>
{
    public void Configure(EntityTypeBuilder<SqlServerProductImageRow> builder)
    {
        builder.ToTable("product_images", "dbo");
        builder.HasKey(row => row.ProductId).HasName("PK_product_images");
        builder.Property(row => row.ProductId).HasColumnName("product_id").ValueGeneratedNever();
        builder.Property(row => row.S3Key).HasColumnName("s3_key").HasMaxLength(512).IsRequired();
        builder.Property(row => row.ContentType).HasColumnName("content_type").HasMaxLength(64).IsRequired();
        builder.Property(row => row.SizeBytes).HasColumnName("size_bytes").IsRequired();
        builder.Property(row => row.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(row => row.UpdatedAt).HasColumnName("updated_at").IsRequired();
        builder.HasOne<SqlServerProductRow>()
            .WithOne()
            .HasForeignKey<SqlServerProductImageRow>(row => row.ProductId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class SqlServerProductAuditRowConfiguration : IEntityTypeConfiguration<SqlServerProductAuditRow>
{
    public void Configure(EntityTypeBuilder<SqlServerProductAuditRow> builder)
    {
        builder.ToTable("product_audit", "dbo");
        builder.HasKey(row => row.Id).HasName("PK_product_audit");
        builder.Property(row => row.Id).HasColumnName("id").UseIdentityColumn();
        builder.Property(row => row.ProductId).HasColumnName("product_id").IsRequired();
        builder.Property(row => row.ActorUserId).HasColumnName("actor_user_id").HasMaxLength(64);
        builder.Property(row => row.Action).HasColumnName("action").HasMaxLength(64).IsRequired();
        builder.Property(row => row.Description).HasColumnName("description").HasColumnType("nvarchar(max)")
            .IsRequired();
        builder.Property(row => row.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.HasIndex(row => new { row.ProductId, row.CreatedAt, row.Id })
            .HasDatabaseName("IX_product_audit_product_created_id");
    }
}

internal sealed class SqlServerOwnerRowConfiguration : IEntityTypeConfiguration<SqlServerOwnerRow>
{
    public void Configure(EntityTypeBuilder<SqlServerOwnerRow> builder)
    {
        builder.ToTable("owner_read_model", "dbo");
        builder.HasKey(row => row.UserId).HasName("PK_owner_read_model");
        builder.Property(row => row.UserId).HasColumnName("user_id").ValueGeneratedNever();
        builder.Property(row => row.Role).HasColumnName("role").HasMaxLength(32).IsRequired();
        builder.Property(row => row.IsActive).HasColumnName("is_active").IsRequired();
        builder.Property(row => row.LastAppliedOutboxId).HasColumnName("last_applied_outbox_id").IsRequired();
        builder.Property(row => row.RoleVersion).HasColumnName("role_version");
        builder.Property(row => row.ActivityVersion).HasColumnName("activity_version");
        builder.HasIndex(row => new { row.UserId, row.IsActive })
            .HasDatabaseName("IX_owner_read_model_user_active");
    }
}

internal sealed class SqlServerProcessedIdentityEventRowConfiguration
    : IEntityTypeConfiguration<SqlServerProcessedIdentityEventRow>
{
    public void Configure(EntityTypeBuilder<SqlServerProcessedIdentityEventRow> builder)
    {
        builder.ToTable("processed_messages", "dbo");
        builder.HasKey(row => row.MessageId).HasName("PK_processed_messages");
        builder.Property(row => row.MessageId).HasColumnName("message_id").ValueGeneratedNever();
        builder.Property(row => row.EventType).HasColumnName("event_type").HasMaxLength(200).IsRequired();
        builder.Property(row => row.ProcessedAt).HasColumnName("processed_at").IsRequired();
        builder.Property(row => row.TraceContext).HasColumnName("trace_context").HasMaxLength(512);
    }
}

internal sealed class SqlServerOwnerSearchStateRowConfiguration
    : IEntityTypeConfiguration<SqlServerOwnerSearchStateRow>
{
    public void Configure(EntityTypeBuilder<SqlServerOwnerSearchStateRow> builder)
    {
        builder.ToTable("search_owner_state", "dbo");
        builder.HasKey(row => row.UserId).HasName("PK_search_owner_state");
        builder.Property(row => row.UserId).HasColumnName("user_id").ValueGeneratedNever();
        builder.Property(row => row.IsActive).HasColumnName("is_active").IsRequired();
        builder.Property(row => row.LastAppliedOutboxId).HasColumnName("last_applied_outbox_id").IsRequired();
    }
}
