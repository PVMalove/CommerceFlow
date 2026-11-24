using Microsoft.EntityFrameworkCore;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Сопоставляет прежнюю витрину товара для проверки импорта и восстановления без ручного SQL.
/// </summary>
/// <param name="options">Подключение тестовой базы Catalog.</param>
internal sealed class CatalogProductProbeContext(DbContextOptions<CatalogProductProbeContext> options) : DbContext(options)
{
    internal DbSet<CatalogProductProbeRow> Products => Set<CatalogProductProbeRow>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var row = modelBuilder.Entity<CatalogProductProbeRow>();
        row.ToTable("products");
        row.HasKey(value => value.Id);
        row.Property(value => value.Id).HasColumnName("id").ValueGeneratedNever();
        row.Property(value => value.Name).HasColumnName("name");
        row.Property(value => value.Description).HasColumnName("description");
        row.Property(value => value.Price).HasColumnName("price");
        row.Property(value => value.Category).HasColumnName("category");
        row.Property(value => value.UserId).HasColumnName("user_id");
        row.Property(value => value.IsActive).HasColumnName("is_active");
        row.Property(value => value.SearchRevision).HasColumnName("search_revision").HasConversion<long>();
        row.Property(value => value.CreatedAt).HasColumnName("created_at");
    }
}
