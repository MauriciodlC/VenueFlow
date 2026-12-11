using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VenueFlow.Domain.Accounts;
using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Inventory;
using VenueFlow.Domain.Pricing;
using VenueFlow.Domain.Venues;
using VenueFlow.Domain.Waitlist;

namespace VenueFlow.Infrastructure.Persistence.Configurations;

internal sealed class WaitlistEntryConfiguration : IEntityTypeConfiguration<WaitlistEntry>
{
    public void Configure(EntityTypeBuilder<WaitlistEntry> builder)
    {
        builder.ToTable("waitlist_entries", table =>
        {
            table.HasCheckConstraint("ck_waitlist_entries_status", "status IN ('Waiting', 'Offered', 'Booked', 'Declined', 'Lapsed')");
            table.HasCheckConstraint("ck_waitlist_entries_party_size", $"party_size BETWEEN 1 AND {Room.MaxCapacity}");
            table.HasCheckConstraint("ck_waitlist_entries_closed", "(status IN ('Waiting', 'Offered')) = (closed_at_utc IS NULL)");
            table.HasCheckConstraint(
                "ck_waitlist_entries_idempotency_key",
                $"char_length(idempotency_key) BETWEEN {IdempotencyKeys.MinLength} AND {IdempotencyKeys.MaxLength}");
        });

        builder.HasKey(entry => entry.Id).HasName("pk_waitlist_entries");
        builder.Property(entry => entry.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(entry => entry.GuestId).HasColumnName("guest_id");
        builder.Property(entry => entry.SlotId).HasColumnName("slot_id");
        builder.Property(entry => entry.QuoteId).HasColumnName("quote_id");
        builder.Property(entry => entry.PartySize).HasColumnName("party_size");
        builder.Property(entry => entry.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        builder.Property(entry => entry.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(IdempotencyKeys.MaxLength).IsRequired();
        builder.Property(entry => entry.JoinedAtUtc).HasColumnName("joined_at_utc");
        builder.Property(entry => entry.ClosedAtUtc).HasColumnName("closed_at_utc");
        builder.Ignore(entry => entry.IsLive);

        builder.HasOne<UserAccount>()
            .WithMany()
            .HasForeignKey(entry => entry.GuestId)
            .HasConstraintName("fk_waitlist_entries_users_guest_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<InventorySlot>()
            .WithMany()
            .HasForeignKey(entry => entry.SlotId)
            .HasConstraintName("fk_waitlist_entries_inventory_slots_slot_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<QuoteSnapshot>()
            .WithMany()
            .HasForeignKey(entry => entry.QuoteId)
            .HasConstraintName("fk_waitlist_entries_quote_snapshots_quote_id")
            .OnDelete(DeleteBehavior.Restrict);

        // A retried POST /waitlist with the same key finds the first entry here.
        builder.HasIndex(entry => new { entry.GuestId, entry.IdempotencyKey })
            .IsUnique()
            .HasDatabaseName("ux_waitlist_entries_guest_id_idempotency_key");

        // One live place in the queue per guest and slot, whatever the keys.
        builder.HasIndex(entry => new { entry.SlotId, entry.GuestId })
            .IsUnique()
            .HasFilter("status IN ('Waiting', 'Offered')")
            .HasDatabaseName("ux_waitlist_entries_live_slot_id_guest_id");

        // The queue: waiting entries of one slot, first come first served.
        builder.HasIndex(entry => new { entry.SlotId, entry.JoinedAtUtc, entry.Id })
            .HasFilter("status = 'Waiting'")
            .HasDatabaseName("ix_waitlist_entries_waiting_queue");

        builder.HasIndex(entry => entry.QuoteId).HasDatabaseName("ix_waitlist_entries_quote_id");
    }
}

internal sealed class WaitlistOfferConfiguration : IEntityTypeConfiguration<WaitlistOffer>
{
    public void Configure(EntityTypeBuilder<WaitlistOffer> builder)
    {
        builder.ToTable("waitlist_offers", table =>
        {
            table.HasCheckConstraint("ck_waitlist_offers_status", "status IN ('Pending', 'Accepted', 'Declined', 'Expired')");
            table.HasCheckConstraint("ck_waitlist_offers_expiry", "expires_at_utc > created_at_utc");
            table.HasCheckConstraint("ck_waitlist_offers_decided", "(status = 'Pending') = (decided_at_utc IS NULL)");
            table.HasCheckConstraint("ck_waitlist_offers_booking", "(status = 'Accepted') = (booking_id IS NOT NULL)");
        });

        builder.HasKey(offer => offer.Id).HasName("pk_waitlist_offers");
        builder.Property(offer => offer.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(offer => offer.EntryId).HasColumnName("entry_id");
        builder.Property(offer => offer.GuestId).HasColumnName("guest_id");
        builder.Property(offer => offer.SlotId).HasColumnName("slot_id");
        builder.Property(offer => offer.HoldId).HasColumnName("hold_id");
        builder.Property(offer => offer.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        builder.Property(offer => offer.CreatedAtUtc).HasColumnName("created_at_utc");
        builder.Property(offer => offer.ExpiresAtUtc).HasColumnName("expires_at_utc");
        builder.Property(offer => offer.DecidedAtUtc).HasColumnName("decided_at_utc");
        builder.Property(offer => offer.BookingId).HasColumnName("booking_id");

        builder.HasOne<WaitlistEntry>()
            .WithMany()
            .HasForeignKey(offer => offer.EntryId)
            .HasConstraintName("fk_waitlist_offers_waitlist_entries_entry_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<UserAccount>()
            .WithMany()
            .HasForeignKey(offer => offer.GuestId)
            .HasConstraintName("fk_waitlist_offers_users_guest_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<InventorySlot>()
            .WithMany()
            .HasForeignKey(offer => offer.SlotId)
            .HasConstraintName("fk_waitlist_offers_inventory_slots_slot_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Hold>()
            .WithMany()
            .HasForeignKey(offer => offer.HoldId)
            .HasConstraintName("fk_waitlist_offers_holds_hold_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Booking>()
            .WithMany()
            .HasForeignKey(offer => offer.BookingId)
            .HasConstraintName("fk_waitlist_offers_bookings_booking_id")
            .OnDelete(DeleteBehavior.Restrict);

        // An offer owns its hold: the same seats are never offered twice.
        builder.HasIndex(offer => offer.HoldId).IsUnique().HasDatabaseName("ux_waitlist_offers_hold_id");

        // At most one pending offer per entry.
        builder.HasIndex(offer => offer.EntryId)
            .IsUnique()
            .HasFilter("status = 'Pending'")
            .HasDatabaseName("ux_waitlist_offers_pending_entry_id");

        builder.HasIndex(offer => offer.BookingId)
            .IsUnique()
            .HasFilter("booking_id IS NOT NULL")
            .HasDatabaseName("ux_waitlist_offers_booking_id");

        // The sweep finds pending offers that ran out, earliest first.
        builder.HasIndex(offer => offer.ExpiresAtUtc)
            .HasFilter("status = 'Pending'")
            .HasDatabaseName("ix_waitlist_offers_pending_expires_at_utc");

        builder.HasIndex(offer => offer.SlotId).HasDatabaseName("ix_waitlist_offers_slot_id");
        builder.HasIndex(offer => offer.GuestId).HasDatabaseName("ix_waitlist_offers_guest_id");
    }
}
