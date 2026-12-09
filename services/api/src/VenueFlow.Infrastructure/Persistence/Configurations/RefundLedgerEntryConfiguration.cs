using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VenueFlow.Domain.Bookings;

namespace VenueFlow.Infrastructure.Persistence.Configurations;

internal sealed class RefundLedgerEntryConfiguration : IEntityTypeConfiguration<RefundLedgerEntry>
{
    public void Configure(EntityTypeBuilder<RefundLedgerEntry> builder)
    {
        builder.ToTable("refund_ledger_entries", table =>
        {
            table.HasCheckConstraint("ck_refund_ledger_entries_kind", "kind IN ('RefundDue', 'RefundSettled')");
            table.HasCheckConstraint("ck_refund_ledger_entries_amount", "amount_minor > 0");
            table.HasCheckConstraint("ck_refund_ledger_entries_currency", "currency ~ '^[A-Z]{3}$'");
        });

        builder.HasKey(item => item.Id).HasName("pk_refund_ledger_entries");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.BookingId).HasColumnName("booking_id");
        builder.Property(item => item.CancellationId).HasColumnName("cancellation_id");
        builder.Property(item => item.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(16);
        builder.Property(item => item.Currency)
            .HasColumnName("currency")
            .HasMaxLength(VenuePricingConfiguration.CurrencyLength)
            .IsFixedLength()
            .IsRequired();
        builder.Property(item => item.AmountMinor).HasColumnName("amount_minor");
        builder.Property(item => item.RecordedAtUtc).HasColumnName("recorded_at_utc");

        builder.HasOne<Booking>()
            .WithMany()
            .HasForeignKey(item => item.BookingId)
            .HasConstraintName("fk_refund_ledger_entries_bookings_booking_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<BookingCancellation>()
            .WithMany()
            .HasForeignKey(item => item.CancellationId)
            .HasConstraintName("fk_refund_ledger_entries_booking_cancellations_cancellation_id")
            .OnDelete(DeleteBehavior.Restrict);

        // One "due" and at most one "settled" entry per booking: a retried worker cannot pay twice.
        builder.HasIndex(item => new { item.BookingId, item.Kind }).IsUnique().HasDatabaseName("ux_refund_ledger_entries_booking_id_kind");
        builder.HasIndex(item => item.CancellationId).HasDatabaseName("ix_refund_ledger_entries_cancellation_id");
    }
}
