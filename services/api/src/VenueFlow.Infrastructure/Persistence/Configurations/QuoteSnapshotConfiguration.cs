using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VenueFlow.Domain.Accounts;
using VenueFlow.Domain.Pricing;
using VenueFlow.Domain.Venues;

namespace VenueFlow.Infrastructure.Persistence.Configurations;

internal sealed class QuoteSnapshotConfiguration : IEntityTypeConfiguration<QuoteSnapshot>
{
    public void Configure(EntityTypeBuilder<QuoteSnapshot> builder)
    {
        builder.ToTable("quote_snapshots", table =>
        {
            table.HasCheckConstraint("ck_quote_snapshots_currency", "currency ~ '^[A-Z]{3}$'");
            table.HasCheckConstraint("ck_quote_snapshots_party_size", $"party_size BETWEEN 1 AND {Room.MaxCapacity}");
            table.HasCheckConstraint("ck_quote_snapshots_slot", "slot_end_utc > slot_start_utc AND slot_minutes > 0");
            table.HasCheckConstraint(
                "ck_quote_snapshots_amounts",
                "hourly_rate_minor >= 0 AND subtotal_minor >= 0 AND service_fee_minor >= 0 AND tax_minor >= 0");
            table.HasCheckConstraint("ck_quote_snapshots_total", "total_minor = subtotal_minor + service_fee_minor + tax_minor");
            table.HasCheckConstraint("ck_quote_snapshots_expiry", "expires_at_utc > created_at_utc");
        });

        builder.HasKey(quote => quote.Id).HasName("pk_quote_snapshots");
        builder.Property(quote => quote.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(quote => quote.GuestId).HasColumnName("guest_id");
        builder.Property(quote => quote.VenueId).HasColumnName("venue_id");
        builder.Property(quote => quote.RoomId).HasColumnName("room_id");
        builder.Property(quote => quote.SlotStartUtc).HasColumnName("slot_start_utc");
        builder.Property(quote => quote.SlotEndUtc).HasColumnName("slot_end_utc");
        builder.Property(quote => quote.LocalDate).HasColumnName("local_date");
        builder.Property(quote => quote.LocalStart).HasColumnName("local_start");
        builder.Property(quote => quote.LocalEnd).HasColumnName("local_end");
        builder.Property(quote => quote.TimeZoneId).HasColumnName("time_zone_id").HasMaxLength(Venue.TimeZoneIdMaxLength).IsRequired();
        builder.Property(quote => quote.PartySize).HasColumnName("party_size");
        builder.Property(quote => quote.Currency)
            .HasColumnName("currency")
            .HasMaxLength(VenuePricingConfiguration.CurrencyLength)
            .IsFixedLength()
            .IsRequired();

        // The rule is copied by value (id and label), not referenced, so editing
        // or deleting rules later cannot change an issued quote.
        builder.Property(quote => quote.PriceRuleId).HasColumnName("price_rule_id");
        builder.Property(quote => quote.PriceRuleLabel).HasColumnName("price_rule_label").HasMaxLength(PriceRule.LabelMaxLength).IsRequired();
        builder.Property(quote => quote.HourlyRateMinor).HasColumnName("hourly_rate_minor");
        builder.Property(quote => quote.SlotMinutes).HasColumnName("slot_minutes");
        builder.Property(quote => quote.SubtotalMinor).HasColumnName("subtotal_minor");
        builder.Property(quote => quote.ServiceFeeBasisPoints).HasColumnName("service_fee_basis_points");
        builder.Property(quote => quote.ServiceFeeFixedMinor).HasColumnName("service_fee_fixed_minor");
        builder.Property(quote => quote.ServiceFeeMinor).HasColumnName("service_fee_minor");
        builder.Property(quote => quote.TaxLabel).HasColumnName("tax_label").HasMaxLength(VenuePricing.TaxLabelMaxLength).IsRequired();
        builder.Property(quote => quote.TaxRateBasisPoints).HasColumnName("tax_rate_basis_points");
        builder.Property(quote => quote.TaxMinor).HasColumnName("tax_minor");
        builder.Property(quote => quote.TotalMinor).HasColumnName("total_minor");
        builder.Property(quote => quote.PricingRevision).HasColumnName("pricing_revision");
        builder.Property(quote => quote.CreatedAtUtc).HasColumnName("created_at_utc");
        builder.Property(quote => quote.ExpiresAtUtc).HasColumnName("expires_at_utc");

        builder.HasOne<UserAccount>()
            .WithMany()
            .HasForeignKey(quote => quote.GuestId)
            .HasConstraintName("fk_quote_snapshots_users_guest_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Venue>()
            .WithMany()
            .HasForeignKey(quote => quote.VenueId)
            .HasConstraintName("fk_quote_snapshots_venues_venue_id")
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Room>()
            .WithMany()
            .HasForeignKey(quote => quote.RoomId)
            .HasConstraintName("fk_quote_snapshots_rooms_room_id")
            .OnDelete(DeleteBehavior.Restrict);

        // "My recent quotes" and the per-guest lookup by id read by guest first.
        builder.HasIndex(quote => new { quote.GuestId, quote.CreatedAtUtc }).HasDatabaseName("ix_quote_snapshots_guest_id_created_at_utc");
        builder.HasIndex(quote => quote.VenueId).HasDatabaseName("ix_quote_snapshots_venue_id");
        builder.HasIndex(quote => quote.RoomId).HasDatabaseName("ix_quote_snapshots_room_id");
    }
}
