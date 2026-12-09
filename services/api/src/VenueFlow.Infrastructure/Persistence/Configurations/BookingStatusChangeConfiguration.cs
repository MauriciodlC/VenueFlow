using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VenueFlow.Domain.Accounts;
using VenueFlow.Domain.Bookings;

namespace VenueFlow.Infrastructure.Persistence.Configurations;

internal sealed class BookingStatusChangeConfiguration : IEntityTypeConfiguration<BookingStatusChange>
{
    private const string Statuses = "'Confirmed', 'CheckedIn', 'Completed', 'Cancelled', 'NoShow', 'RefundPending', 'Refunded'";

    public void Configure(EntityTypeBuilder<BookingStatusChange> builder)
    {
        builder.ToTable("booking_status_changes", table =>
        {
            table.HasCheckConstraint("ck_booking_status_changes_to_status", $"to_status IN ({Statuses})");
            table.HasCheckConstraint("ck_booking_status_changes_from_status", $"from_status IS NULL OR from_status IN ({Statuses})");
            table.HasCheckConstraint("ck_booking_status_changes_version", "version >= 1 AND (from_status IS NULL) = (version = 1)");
            table.HasCheckConstraint("ck_booking_status_changes_reason", $"char_length(reason) BETWEEN 1 AND {BookingStatusChange.ReasonMaxLength}");
        });

        builder.HasKey(item => item.Id).HasName("pk_booking_status_changes");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.BookingId).HasColumnName("booking_id");
        builder.Property(item => item.Version).HasColumnName("version");
        builder.Property(item => item.FromStatus).HasColumnName("from_status").HasConversion<string>().HasMaxLength(16);
        builder.Property(item => item.ToStatus).HasColumnName("to_status").HasConversion<string>().HasMaxLength(16);
        builder.Property(item => item.ActorId).HasColumnName("actor_id");
        builder.Property(item => item.Reason).HasColumnName("reason").HasMaxLength(BookingStatusChange.ReasonMaxLength).IsRequired();
        builder.Property(item => item.OccurredAtUtc).HasColumnName("occurred_at_utc");

        builder.HasOne<Booking>()
            .WithMany()
            .HasForeignKey(item => item.BookingId)
            .HasConstraintName("fk_booking_status_changes_bookings_booking_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<UserAccount>()
            .WithMany()
            .HasForeignKey(item => item.ActorId)
            .HasConstraintName("fk_booking_status_changes_users_actor_id")
            .OnDelete(DeleteBehavior.Restrict);

        // Every version of a booking is recorded exactly once.
        builder.HasIndex(item => new { item.BookingId, item.Version }).IsUnique().HasDatabaseName("ux_booking_status_changes_booking_id_version");
        builder.HasIndex(item => item.ActorId).HasDatabaseName("ix_booking_status_changes_actor_id");
    }
}
