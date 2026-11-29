using MassTransit;
using ProductsFlow.Persistence.Postgres.EntityFramework;
using Microsoft.EntityFrameworkCore;

namespace ProductsFlow.Support.Infrastructure.Persistence;

internal sealed class SupportDbContext : DbContext
{
    public SupportDbContext(DbContextOptions<SupportDbContext> options) : base(options)
    {
    }

    public DbSet<SupportIntakeRow> Intakes => Set<SupportIntakeRow>();
    public DbSet<SupportTicketRow> Tickets => Set<SupportTicketRow>();
    public DbSet<TelegramGrantRow> TelegramGrants => Set<TelegramGrantRow>();
    public DbSet<SupportNotificationRow> Notifications => Set<SupportNotificationRow>();
    public DbSet<TelegramWebhookUpdateRow> TelegramWebhookUpdates => Set<TelegramWebhookUpdateRow>();

    public DbSet<DeletedSupportUser> DeletedUsers => Set<DeletedSupportUser>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("support");
        modelBuilder.AddTransactionalOutboxEntities();
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PostgresStorageContext).Assembly);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(SupportDbContext).Assembly);
        modelBuilder.Entity<DeletedSupportUser>().ToTable("deleted_users");
    }
}
