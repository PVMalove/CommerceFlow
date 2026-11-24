using Microsoft.EntityFrameworkCore;

namespace ProductsFlow.Infrastructure.IntegrationTests;

/// <summary>
/// Записывает только четыре столбца прежней схемы для проверки обновления базы без ручного SQL.
/// </summary>
/// <param name="options">Подключение отдельной тестовой базы.</param>
internal sealed class LegacyCatalogOwnersContext(DbContextOptions<LegacyCatalogOwnersContext> options) : DbContext(options)
{
    internal DbSet<LegacyCatalogOwner> Owners => Set<LegacyCatalogOwner>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var owner = modelBuilder.Entity<LegacyCatalogOwner>();
        owner.ToTable("owner_read_model");
        owner.HasKey(row => row.UserId);
        owner.Property(row => row.UserId).HasColumnName("user_id").ValueGeneratedNever();
        owner.Property(row => row.Role).HasColumnName("role");
        owner.Property(row => row.IsActive).HasColumnName("is_active");
        owner.Property(row => row.LastAppliedOutboxId).HasColumnName("last_applied_outbox_id");
    }
}
