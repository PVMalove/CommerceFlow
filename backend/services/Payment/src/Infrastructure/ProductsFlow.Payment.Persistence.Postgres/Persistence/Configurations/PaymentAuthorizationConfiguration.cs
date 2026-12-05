using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Payment.Persistence.Postgres.Persistence.Models;
using ProductsFlow.Payment.Domain.Enums;
using ProductsFlow.Payment.Domain.ValueObjects;

namespace Payment.Persistence.Postgres.Persistence.Configurations;

internal sealed class PaymentAuthorizationConfiguration : IEntityTypeConfiguration<PaymentAuthorizationRow>
{
    /// <summary>
    /// Настраивает таблицу, столбцы, связи и ограничения модели EF Core.
    /// </summary>
    /// <param name="builder">Построитель конфигурации EF Core.</param>
    public void Configure(EntityTypeBuilder<PaymentAuthorizationRow> builder)
    {
        builder.ToTable("payment_authorizations");
        builder.HasKey(payment => payment.Id);
        builder.Property(payment => payment.Id).HasColumnName("id");
        builder.Property(payment => payment.IdempotencyKey).HasColumnName("idempotency_key");
        builder.HasIndex(payment => payment.IdempotencyKey).IsUnique()
            .HasDatabaseName("payment_authorizations_idempotency_key_key");
        builder.Property(payment => payment.Amount).HasColumnName("amount");
        builder.Property(payment => payment.PaymentMethodToken).HasColumnName("payment_method_token");
        builder.Property(payment => payment.Status).HasColumnName("status").HasConversion(
            status => SerializeStatus(status), value => ParseStatus(value));
        builder.Property(payment => payment.VoidIdempotencyKey).HasColumnName("void_idempotency_key");
        builder.HasIndex(payment => payment.VoidIdempotencyKey).IsUnique();
        builder.Property(payment => payment.CaptureIdempotencyKey).HasColumnName("capture_idempotency_key");
        builder.HasIndex(payment => payment.CaptureIdempotencyKey).IsUnique();
        builder.Property(payment => payment.CreatedAt).HasColumnName("created_at");
    }

    internal static string SerializeStatus(PaymentAuthorizationStatus status) => status switch
    {
        PaymentAuthorizationStatus.Authorized => "authorized",
        PaymentAuthorizationStatus.Declined => "declined",
        PaymentAuthorizationStatus.AuthorizationUnknown => "authorization_unknown",
        PaymentAuthorizationStatus.Voided => "voided",
        PaymentAuthorizationStatus.Captured => "captured",
        PaymentAuthorizationStatus.CaptureUnknown => "capture_unknown",
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };

    private static PaymentAuthorizationStatus ParseStatus(string status) => status switch
    {
        "authorized" => PaymentAuthorizationStatus.Authorized,
        "declined" => PaymentAuthorizationStatus.Declined,
        "authorization_unknown" => PaymentAuthorizationStatus.AuthorizationUnknown,
        "voided" => PaymentAuthorizationStatus.Voided,
        "captured" => PaymentAuthorizationStatus.Captured,
        "capture_unknown" => PaymentAuthorizationStatus.CaptureUnknown,
        _ => throw new InvalidDataException("Unknown payment status in stored authorization.")
    };
}
