using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VenueFlow.Domain.Accounts;
using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Inventory;
using VenueFlow.Domain.Pricing;
using VenueFlow.Domain.Venues;

namespace VenueFlow.Infrastructure.Persistence.Configurations;

internal sealed class BookingConfiguration : IEntityTypeConfiguration<Booking>
{
    public void Configure(EntityTypeBuilder<Booking> builder)
    {
        builder.ToTable("bookings", table =>
        {
            table.HasCheckConstraint(
                "ck_bookings_status",
                "status IN ('Confirmed', 'CheckedIn', 'Completed', 'Cancelled', 'NoShow', 'RefundPending', 'Refunded')");
            table.HasCheckConstraint("ck_bookings_quantity", $"quantity BETWEEN 1 AND {Room.MaxCapacity}");
            table.HasCheckConstraint("ck_bookings_currency", "currency ~ '^[A-Z]{3}$'");
            table.HasCheckConstraint("ck_bookings_total", "total_minor >= 0");
            table.HasCheckConstraint("ck_bookings_confirmation_code", "confirmation_code ~ '^VF-[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}$'");
            table.HasCheckConstraint(
                "ck_bookings_idempotency_key",
                $"char_length(idempotency_key) BETWEEN {IdempotencyKeys.MinLength} AND {IdempotencyKeys.MaxLength}");
        });

        builder.HasKey(booking => booking.Id).HasName("pk_bookings");
        builder.Property(booking => booking.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(booking => booking.GuestId).HasColumnName("guest_id");
        builder.Property(booking => booking.HoldId).HasColumnName("hold_id");
        builder.Property(booking => booking.QuoteId).HasColumnName("quote_id");
        builder.Property(booking => booking.SlotId).HasColumnName("slot_id");
        builder.Property(booking => booking.Quantity).HasColumnName("quantity");
        builder.Property(booking => booking.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        builder.Property(booking => booking.ConfirmationCode)
            .HasColumnName("confirmation_code")
            .HasMaxLength(Booking.ConfirmationCodeLength)
            .IsFixedLength()
            .IsRequired();
        builder.Property(booking => booking.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(IdempotencyKeys.MaxLength).IsRequired();
        builder.Property(booking => booking.Currency)
            .HasColumnName("currency")
            .HasMaxLength(VenuePricingConfiguration.CurrencyLength)
            .IsFixedLength()
            .IsRequired();
        builder.Property(booking => booking.TotalMinor).HasColumnName("total_minor");
        builder.Property(booking => booking.ConfirmedAtUtc).HasColumnName("confirmed_at_utc");
        builder.Property(booking => booking.UpdatedAtUtc).HasColumnName("updated_at_utc");
        builder.Property(booking => booking.Version).HasColumnName("version").IsConcurrencyToken();
        builder.Ignore(booking => booking.HoldsCapacity);

        builder.HasOne<UserAccount>()
            .WithMany()
            .HasForeignKey(booking => booking.GuestId)
            .HasConstraintName("fk_bookings_users_guest_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Hold>()
            .WithOne()
            .HasForeignKey<Booking>(booking => booking.HoldId)
            .HasConstraintName("fk_bookings_holds_hold_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<QuoteSnapshot>()
            .WithMany()
            .HasForeignKey(booking => booking.QuoteId)
            .HasConstraintName("fk_bookings_quote_snapshots_quote_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<InventorySlot>()
            .WithMany()
            .HasForeignKey(booking => booking.SlotId)
            .HasConstraintName("fk_bookings_inventory_slots_slot_id")
            .OnDelete(DeleteBehavior.Restrict);

        // One booking per hold, ever: confirming a hold twice cannot make two bookings.
        builder.HasIndex(booking => booking.HoldId).IsUnique().HasDatabaseName("ux_bookings_hold_id");

        // Invariant 6: a key confirms at most one booking per guest.
        builder.HasIndex(booking => new { booking.GuestId, booking.IdempotencyKey })
            .IsUnique()
            .HasDatabaseName("ux_bookings_guest_id_idempotency_key");

        builder.HasIndex(booking => booking.ConfirmationCode).IsUnique().HasDatabaseName("ux_bookings_confirmation_code");
        builder.HasIndex(booking => new { booking.SlotId, booking.Status }).HasDatabaseName("ix_bookings_slot_id_status");
        builder.HasIndex(booking => new { booking.GuestId, booking.ConfirmedAtUtc }).HasDatabaseName("ix_bookings_guest_id_confirmed_at_utc");
        builder.HasIndex(booking => booking.QuoteId).HasDatabaseName("ix_bookings_quote_id");
    }
}
