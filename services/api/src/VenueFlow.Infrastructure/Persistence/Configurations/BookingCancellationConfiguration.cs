using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VenueFlow.Domain.Accounts;
using VenueFlow.Domain.Bookings;

namespace VenueFlow.Infrastructure.Persistence.Configurations;

internal sealed class BookingCancellationConfiguration : IEntityTypeConfiguration<BookingCancellation>
{
    public void Configure(EntityTypeBuilder<BookingCancellation> builder)
    {
        builder.ToTable("booking_cancellations", table =>
        {
            table.HasCheckConstraint("ck_booking_cancellations_amounts", "refund_minor >= 0 AND fee_minor >= 0 AND refund_minor + fee_minor = total_minor");
            table.HasCheckConstraint("ck_booking_cancellations_refund_basis_points", "refund_basis_points BETWEEN 0 AND 10000");
            table.HasCheckConstraint("ck_booking_cancellations_notice", "notice_minutes >= 0");
            table.HasCheckConstraint("ck_booking_cancellations_currency", "currency ~ '^[A-Z]{3}$'");
        });

        builder.HasKey(item => item.Id).HasName("pk_booking_cancellations");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.BookingId).HasColumnName("booking_id");
        builder.Property(item => item.CancelledById).HasColumnName("cancelled_by_id");
        builder.Property(item => item.PolicyVersion).HasColumnName("policy_version").HasMaxLength(CancellationPolicy.VersionMaxLength).IsRequired();
        builder.Property(item => item.WindowCode).HasColumnName("window_code").HasMaxLength(CancellationPolicy.WindowCodeMaxLength).IsRequired();
        builder.Property(item => item.NoticeMinutes).HasColumnName("notice_minutes");
        builder.Property(item => item.RefundBasisPoints).HasColumnName("refund_basis_points");
        builder.Property(item => item.Currency)
            .HasColumnName("currency")
            .HasMaxLength(VenuePricingConfiguration.CurrencyLength)
            .IsFixedLength()
            .IsRequired();
        builder.Property(item => item.TotalMinor).HasColumnName("total_minor");
        builder.Property(item => item.RefundMinor).HasColumnName("refund_minor");
        builder.Property(item => item.FeeMinor).HasColumnName("fee_minor");
        builder.Property(item => item.CancelledAtUtc).HasColumnName("cancelled_at_utc");

        builder.HasOne<Booking>()
            .WithOne()
            .HasForeignKey<BookingCancellation>(item => item.BookingId)
            .HasConstraintName("fk_booking_cancellations_bookings_booking_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<UserAccount>()
            .WithMany()
            .HasForeignKey(item => item.CancelledById)
            .HasConstraintName("fk_booking_cancellations_users_cancelled_by_id")
            .OnDelete(DeleteBehavior.Restrict);

        // A booking is cancelled at most once, however many requests race.
        builder.HasIndex(item => item.BookingId).IsUnique().HasDatabaseName("ux_booking_cancellations_booking_id");
        builder.HasIndex(item => item.CancelledById).HasDatabaseName("ix_booking_cancellations_cancelled_by_id");
    }
}
