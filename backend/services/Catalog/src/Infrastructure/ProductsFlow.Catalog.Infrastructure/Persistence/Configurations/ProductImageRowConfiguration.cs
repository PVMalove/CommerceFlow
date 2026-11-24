using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ProductsFlow.Catalog.Infrastructure.Persistence.Models;

namespace ProductsFlow.Catalog.Infrastructure.Persistence.Configurations;

/// <summary>
/// Сопоставляет записи с таблицей <c>product_images</c>.
/// </summary>
internal sealed class ProductImageRowConfiguration : IEntityTypeConfiguration<ProductImageRow>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<ProductImageRow> builder)
    {
        builder.ToTable("product_images");
        builder.HasKey(row => row.Id).HasName("product_images_pkey");
        builder.Property(row => row.Id).HasColumnName("id");
        builder.Property(row => row.ProductId).HasColumnName("product_id");
        builder.Property(row => row.S3Key).HasColumnName("s3_key");
        builder.Property(row => row.ContentType).HasColumnName("content_type");
        builder.Property(row => row.SizeBytes).HasColumnName("size_bytes");
        builder.Property(row => row.CreatedAt).HasColumnName("created_at");
        builder.Property(row => row.UpdatedAt).HasColumnName("updated_at");
        builder.Property(row => row.Id).UseIdentityByDefaultColumn();
        builder.Property(row => row.S3Key).HasMaxLength(512);
        builder.Property(row => row.ContentType).HasMaxLength(100);
        builder.HasIndex(row => row.ProductId).IsUnique().HasDatabaseName("product_images_product_id_key");
        builder.HasOne<ProductRow>().WithOne().HasForeignKey<ProductImageRow>(row => row.ProductId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
