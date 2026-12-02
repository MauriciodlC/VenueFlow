using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VenueFlow.Domain.Pricing;
using VenueFlow.Domain.Venues;

namespace VenueFlow.Infrastructure.Persistence.Configurations;

internal sealed class VenuePricingConfiguration : IEntityTypeConfiguration<VenuePricing>
{
    public const int CurrencyLength = 3;

    public void Configure(EntityTypeBuilder<VenuePricing> builder)
    {
        builder.ToTable("venue_pricing", table =>
        {
            table.HasCheckConstraint("ck_venue_pricing_currency", "currency ~ '^[A-Z]{3}$'");
            table.HasCheckConstraint(
                "ck_venue_pricing_service_fee",
                $"service_fee_basis_points BETWEEN 0 AND {VenuePricing.MaxServiceFeeBasisPoints} AND service_fee_fixed_minor BETWEEN 0 AND {VenuePricing.MaxServiceFeeFixedMinor}");
            table.HasCheckConstraint("ck_venue_pricing_tax_rate", $"tax_rate_basis_points BETWEEN 0 AND {VenuePricing.MaxTaxRateBasisPoints}");
        });

        builder.HasKey(pricing => pricing.VenueId).HasName("pk_venue_pricing");
        builder.Property(pricing => pricing.VenueId).HasColumnName("venue_id").ValueGeneratedNever();
        builder.Property(pricing => pricing.Currency)
            .HasColumnName("currency")
            .HasMaxLength(CurrencyLength)
            .IsFixedLength()
            .IsRequired();
        builder.Property(pricing => pricing.ServiceFeeBasisPoints).HasColumnName("service_fee_basis_points");
        builder.Property(pricing => pricing.ServiceFeeFixedMinor).HasColumnName("service_fee_fixed_minor");
        builder.Property(pricing => pricing.TaxLabel).HasColumnName("tax_label").HasMaxLength(VenuePricing.TaxLabelMaxLength).IsRequired();
        builder.Property(pricing => pricing.TaxRateBasisPoints).HasColumnName("tax_rate_basis_points");

        // Each save bumps the revision; quotes record the revision they used.
        builder.Property(pricing => pricing.Revision).HasColumnName("revision").IsConcurrencyToken();

        builder.HasOne<Venue>()
            .WithOne()
            .HasForeignKey<VenuePricing>(pricing => pricing.VenueId)
            .HasConstraintName("fk_venue_pricing_venues_venue_id")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(pricing => pricing.Rules)
            .WithOne()
            .HasForeignKey(rule => rule.VenueId)
            .HasConstraintName("fk_price_rules_venue_pricing_venue_id")
            .OnDelete(DeleteBehavior.Cascade);

        builder.Navigation(pricing => pricing.Rules).HasField("_rules").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
