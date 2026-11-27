using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ProductsFlow.Support.Infrastructure.Persistence.Configurations;

internal sealed class SupportTicketRowConfiguration : IEntityTypeConfiguration<SupportTicketRow>
{
    public void Configure(EntityTypeBuilder<SupportTicketRow> builder)
    {
        builder.ToTable("tickets");
        builder.Property(row => row.State).HasColumnType("jsonb");
        builder.HasIndex(row => row.State).HasMethod("gin");
        builder.HasIndex(row => new { row.CreatedAt, row.Id });
        builder.Property(row => row.Subject).HasMaxLength(200);
        builder.Property(row => row.Version).IsConcurrencyToken();
        builder.HasIndex(row => new { row.Status, row.CreatedAt, row.Id });
        builder.HasIndex(row => new { row.AuthorId, row.CreatedAt, row.Id });
    }
}
