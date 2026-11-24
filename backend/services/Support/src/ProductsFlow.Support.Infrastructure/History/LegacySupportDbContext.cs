using Microsoft.EntityFrameworkCore;
using ProductsFlow.Support.Domain.Snapshots;

namespace ProductsFlow.Support.Infrastructure.History;

internal sealed class LegacySupportDbContext : DbContext
{
    public LegacySupportDbContext(DbContextOptions<LegacySupportDbContext> options) : base(options)
    {
    }

    public DbSet<LegacyTicket> Tickets => Set<LegacyTicket>();
    public DbSet<TicketMessageState> Messages => Set<TicketMessageState>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var tickets = modelBuilder.Entity<LegacyTicket>();
        tickets.ToTable("tickets", "public");
        tickets.Property(row => row.Id).HasColumnName("id");
        tickets.Property(row => row.AuthorId).HasColumnName("author_id");
        tickets.Property(row => row.Subject).HasColumnName("subject");
        tickets.Property(row => row.Status).HasColumnName("status");
        tickets.Property(row => row.CreatedAt).HasColumnName("created_at");

        var messages = modelBuilder.Entity<TicketMessageState>();
        messages.ToTable("ticket_messages", "public");
        messages.Property(row => row.Id).HasColumnName("id");
        messages.Property(row => row.TicketId).HasColumnName("ticket_id");
        messages.Property(row => row.AuthorId).HasColumnName("author_id");
        messages.Property(row => row.Body).HasColumnName("body");
        messages.Property(row => row.CreatedAt).HasColumnName("created_at");
        messages.Property(row => row.IsSystem).HasColumnName("is_system");
        messages.Property(row => row.IsDeleted).HasColumnName("is_deleted");
    }
}
