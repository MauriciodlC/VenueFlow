using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VenueFlow.Domain.Accounts;
using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Inventory;
using VenueFlow.Domain.Pricing;
using VenueFlow.Domain.Venues;

namespace VenueFlow.Infrastructure.Persistence.Configurations;

internal sealed class HoldConfiguration : IEntityTypeConfiguration<Hold>
{
    public void Configure(EntityTypeBuilder<Hold> builder)
    {
        builder.ToTable("holds", table =>
        {
            table.HasCheckConstraint("ck_holds_status", "status IN ('Active', 'Confirmed', 'Expired', 'Released')");
            table.HasCheckConstraint("ck_holds_quantity", $"quantity BETWEEN 1 AND {Room.MaxCapacity}");
            table.HasCheckConstraint("ck_holds_expiry", "expires_at_utc > created_at_utc");
            table.HasCheckConstraint("ck_holds_closed", "(status = 'Active') = (closed_at_utc IS NULL)");
            table.HasCheckConstraint(
                "ck_holds_idempotency_key",
                $"char_length(idempotency_key) BETWEEN {IdempotencyKeys.MinLength} AND {IdempotencyKeys.MaxLength}");
        });

        builder.HasKey(hold => hold.Id).HasName("pk_holds");
        builder.Property(hold => hold.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(hold => hold.GuestId).HasColumnName("guest_id");
        builder.Property(hold => hold.SlotId).HasColumnName("slot_id");
        builder.Property(hold => hold.QuoteId).HasColumnName("quote_id");
        builder.Property(hold => hold.Quantity).HasColumnName("quantity");
        builder.Property(hold => hold.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16);
        builder.Property(hold => hold.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(IdempotencyKeys.MaxLength).IsRequired();
        builder.Property(hold => hold.CreatedAtUtc).HasColumnName("created_at_utc");
        builder.Property(hold => hold.ExpiresAtUtc).HasColumnName("expires_at_utc");
        builder.Property(hold => hold.ClosedAtUtc).HasColumnName("closed_at_utc");

        builder.HasOne<UserAccount>()
            .WithMany()
            .HasForeignKey(hold => hold.GuestId)
            .HasConstraintName("fk_holds_users_guest_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<InventorySlot>()
            .WithMany()
            .HasForeignKey(hold => hold.SlotId)
            .HasConstraintName("fk_holds_inventory_slots_slot_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<QuoteSnapshot>()
            .WithMany()
            .HasForeignKey(hold => hold.QuoteId)
            .HasConstraintName("fk_holds_quote_snapshots_quote_id")
            .OnDelete(DeleteBehavior.Restrict);

        // A retried POST /holds with the same key finds the first hold here; two
        // racing first attempts cannot both insert.
        builder.HasIndex(hold => new { hold.GuestId, hold.IdempotencyKey })
            .IsUnique()
            .HasDatabaseName("ux_holds_guest_id_idempotency_key");

        // The capacity check sums active holds per slot while the slot row is locked.
        builder.HasIndex(hold => new { hold.SlotId, hold.Status, hold.ExpiresAtUtc })
            .HasDatabaseName("ix_holds_slot_id_status_expires_at_utc");
        builder.HasIndex(hold => hold.QuoteId).HasDatabaseName("ix_holds_quote_id");

        // The expiry sweep claims active holds whose time ran out, earliest first.
        builder.HasIndex(hold => hold.ExpiresAtUtc)
            .HasFilter("status = 'Active'")
            .HasDatabaseName("ix_holds_active_expires_at_utc");
    }
}
