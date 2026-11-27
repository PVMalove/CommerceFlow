using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ProductsFlow.Support.Infrastructure.Persistence.Configurations;

internal sealed class SupportIntakeRowConfiguration : IEntityTypeConfiguration<SupportIntakeRow>
{
    public void Configure(EntityTypeBuilder<SupportIntakeRow> builder)
    {
        builder.ToTable("intakes");
        builder.Property(row => row.SourceKey).HasMaxLength(120);
        builder.Property(row => row.Subject).HasMaxLength(200);
        builder.Property(row => row.LeaseId).IsConcurrencyToken();
        builder.HasIndex(row => new { row.AuthorId, row.SourceKey }).IsUnique();
        builder.HasIndex(row => new { row.Status, row.AvailableAt, row.Id });
    }
}
