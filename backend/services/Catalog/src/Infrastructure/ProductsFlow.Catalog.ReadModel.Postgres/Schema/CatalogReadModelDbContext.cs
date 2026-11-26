using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ProductsFlow.Catalog.ReadModel.Postgres.Schema;

/// <summary>
/// Контекст EF Core выделенной PostgreSQL Read-Model БД — используется для версионирования DDL-схемы и миграций
/// (горячее чтение и атомарные <c>ON CONFLICT</c> проекции выполняются напрямую через <c>NpgsqlDataSource</c>).
/// </summary>
/// <param name="options">Настройки подключения PostgreSQL Read-Model БД.</param>
public sealed class CatalogReadModelDbContext(DbContextOptions<CatalogReadModelDbContext> options) : DbContext(options)
{
    /// <summary>
    /// Материализованные сборные карточки товаров (<c>catalog_product_cards</c>).
    /// </summary>
    public DbSet<CatalogProductCardRow> ProductCards => Set<CatalogProductCardRow>();

    /// <summary>
    /// Таблица дедупликации событий проекции (<c>processed_read_model_events</c>).
    /// </summary>
    public DbSet<ProcessedReadModelEventRow> ProcessedEvents => Set<ProcessedReadModelEventRow>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new CatalogProductCardRowConfiguration());
        modelBuilder.ApplyConfiguration(new ProcessedReadModelEventRowConfiguration());
        modelBuilder.Entity<CatalogCardOwnerRow>(builder =>
        {
            builder.ToTable("catalog_card_owners");
            builder.HasKey(row => row.Id);
            builder.Property(row => row.Id).HasColumnName("identity_id").ValueGeneratedNever();
            builder.Property(row => row.Role).HasColumnName("identity_role").HasMaxLength(32);
            builder.Property(row => row.IsActive).HasColumnName("identity_is_active");
            builder.Property(row => row.RoleVersion).HasColumnName("role_version");
            builder.Property(row => row.ActivityVersion).HasColumnName("activity_version");
        });
        modelBuilder.Entity<CatalogCardSaleEventRow>(builder =>
        {
            builder.ToTable("catalog_card_sales_events");
            builder.HasKey(row => new { row.ProductId, row.OrderEventId });
            builder.Property(row => row.ProductId).HasColumnName("product_id");
            builder.Property(row => row.OrderEventId).HasColumnName("order_event_id");
        });
    }
}

internal sealed class CatalogProductCardRowConfiguration : IEntityTypeConfiguration<CatalogProductCardRow>
{
    public void Configure(EntityTypeBuilder<CatalogProductCardRow> builder)
    {
        builder.ToTable("catalog_product_cards");
        builder.HasKey(row => row.ProductId).HasName("catalog_product_cards_pkey");

        builder.Property(row => row.ProductId).HasColumnName("product_id").ValueGeneratedNever();
        builder.Property(row => row.TenantId).HasColumnName("tenant_id");
        builder.HasIndex(row => new { row.TenantId, row.CreatedAtUtc, row.ProductId })
            .HasDatabaseName("ix_catalog_cards_tenant_newest")
            .IsDescending(false, true, true)
            .HasFilter("status = 'active' AND tenant_id IS NOT NULL");
        builder.HasIndex(row => new { row.TenantId, row.Price, row.ProductId })
            .HasDatabaseName("ix_catalog_cards_tenant_price")
            .HasFilter("status = 'active' AND tenant_id IS NOT NULL");
        builder.Property(row => row.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
        builder.Property(row => row.Description).HasColumnName("description").IsRequired();
        builder.Property(row => row.Price).HasColumnName("price").HasColumnType("numeric(18,2)").IsRequired();
        builder.Property(row => row.Category).HasColumnName("category").HasMaxLength(200).IsRequired();
        builder.Property(row => row.Status).HasColumnName("status").HasMaxLength(16).IsRequired();
        builder.Property(row => row.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(row => row.ImageS3Key).HasColumnName("image_s3_key").HasMaxLength(512);
        builder.Property(row => row.ImageUpdatedAtUtc).HasColumnName("image_updated_at_utc");
        builder.Property(row => row.OwnerId).HasColumnName("owner_id").IsRequired();
        builder.Property(row => row.OwnerRole).HasColumnName("owner_role").HasMaxLength(32).IsRequired();
        builder.Property(row => row.OwnerIsActive).HasColumnName("owner_is_active").IsRequired();
        builder.Property(row => row.AvailableStock).HasColumnName("available_stock").HasDefaultValue(0).IsRequired();
        builder.Property(row => row.ReservedStock).HasColumnName("reserved_stock").HasDefaultValue(0).IsRequired();
        builder.Property(row => row.TotalSoldCount).HasColumnName("total_sold_count").HasDefaultValue(0L).IsRequired();
        builder.Property(row => row.LastSoldAtUtc).HasColumnName("last_sold_at_utc");
        builder.Property(row => row.CatalogSearchRevision).HasColumnName("catalog_search_revision").HasDefaultValue(0)
            .IsRequired();
        builder.Property(row => row.OwnerProjectionVersion).HasColumnName("owner_projection_version")
            .HasDefaultValue(0L).IsRequired();
        builder.Property(row => row.InventoryProjectionVersion).HasColumnName("inventory_projection_version")
            .HasDefaultValue(0L).IsRequired();
        builder.Property(row => row.OrderProjectionVersion).HasColumnName("order_projection_version")
            .HasDefaultValue(0L).IsRequired();

        builder.Property(row => row.LegacyOrderCutoff).HasColumnName("legacy_order_cutoff").HasDefaultValue(0L);

        // Частичные индексы PostgreSQL индексируют активные карточки. Видимость владельца проверяется при чтении.
        builder.HasIndex(row => new { row.CreatedAtUtc, row.ProductId })
            .HasDatabaseName("ix_catalog_cards_public_newest")
            .IsDescending(true, true)
            .HasFilter("status = 'active'");

        builder.HasIndex(row => new { row.Price, row.ProductId })
            .HasDatabaseName("ix_catalog_cards_public_price")
            .HasFilter("status = 'active'");

        builder.HasIndex(row => new { row.TotalSoldCount, row.ProductId })
            .HasDatabaseName("ix_catalog_cards_public_popular")
            .IsDescending(true, true)
            .HasFilter("status = 'active'");

        builder.HasIndex(row => new { row.Category, row.TotalSoldCount, row.ProductId })
            .HasDatabaseName("ix_catalog_cards_public_in_stock")
            .HasFilter("status = 'active' AND available_stock > 0");

        builder.HasIndex(row => row.OwnerId).HasDatabaseName("ix_catalog_cards_owner_id");
    }
}

internal sealed class ProcessedReadModelEventRowConfiguration : IEntityTypeConfiguration<ProcessedReadModelEventRow>
{
    public void Configure(EntityTypeBuilder<ProcessedReadModelEventRow> builder)
    {
        builder.ToTable("processed_read_model_events");
        builder.HasKey(row => row.EventId).HasName("processed_read_model_events_pkey");
        builder.Property(row => row.EventId).HasColumnName("event_id").ValueGeneratedNever();
        builder.Property(row => row.Source).HasColumnName("source").HasMaxLength(32).IsRequired();
        builder.Property(row => row.ProcessedAtUtc).HasColumnName("processed_at_utc").IsRequired();
    }
}
