using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Catalog.Infrastructure.Persistence.Models;

namespace ProductsFlow.Catalog.Infrastructure.Persistence.Configurations;

/// <summary>
/// Сопоставляет записи с таблицей <c>products</c>.
/// </summary>
internal sealed class ProductRowConfiguration : IEntityTypeConfiguration<ProductRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<ProductRow> builder)
    {
        builder.ToTable("products");
        builder.HasKey(row => row.Id).HasName("products_pkey");
        builder.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(row => row.Name).HasColumnName("name");
        builder.Property(row => row.Description).HasColumnName("description");
        builder.Property(row => row.Price).HasColumnName("price");
        builder.Property(row => row.Category).HasColumnName("category");
        builder.Property(row => row.UserId).HasColumnName("user_id");
        builder.Property(row => row.IsActive).HasColumnName("is_active");
        builder.Property(row => row.SearchRevision).HasColumnName("search_revision");
        builder.Property(row => row.CreatedAt).HasColumnName("created_at");
        builder.Property(row => row.Name).HasMaxLength(100);
        builder.Property(row => row.Category).HasMaxLength(100);
        builder.Property(row => row.SearchRevision).HasConversion<long>();
        builder.HasIndex(row => row.Category).HasDatabaseName("ix_products_category");
        builder.HasIndex(row => row.Price).HasDatabaseName("ix_products_price");
        builder.HasIndex(row => row.UserId).HasDatabaseName("ix_products_user_id");
        builder.HasIndex(row => new { row.IsActive, row.CreatedAt, row.Id })
            .HasDatabaseName("ix_products_is_active_created_at_id");
    }
}
