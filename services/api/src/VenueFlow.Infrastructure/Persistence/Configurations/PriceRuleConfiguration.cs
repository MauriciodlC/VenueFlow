using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VenueFlow.Domain.Pricing;
using VenueFlow.Domain.Venues;

namespace VenueFlow.Infrastructure.Persistence.Configurations;

internal sealed class PriceRuleConfiguration : IEntityTypeConfiguration<PriceRule>
{
    public void Configure(EntityTypeBuilder<PriceRule> builder)
    {
        builder.ToTable("price_rules", table =>
        {
            // Bit n is .NET DayOfWeek n (0 = Sunday); 0 means every day.
            table.HasCheckConstraint("ck_price_rules_weekday_mask", $"weekday_mask BETWEEN 0 AND {PriceRule.AllWeekdaysMask}");
            table.HasCheckConstraint(
                "ck_price_rules_window",
                "(start_local IS NULL AND end_local IS NULL) OR (start_local IS NOT NULL AND end_local IS NOT NULL AND end_local > start_local)");
            table.HasCheckConstraint("ck_price_rules_hourly_rate", $"hourly_rate_minor BETWEEN 0 AND {PriceRule.MaxHourlyRateMinor}");
            table.HasCheckConstraint("ck_price_rules_position", "position >= 0");
        });

        builder.HasKey(rule => rule.Id).HasName("pk_price_rules");
        builder.Property(rule => rule.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(rule => rule.VenueId).HasColumnName("venue_id");
        builder.Property(rule => rule.Position).HasColumnName("position");
        builder.Property(rule => rule.Label).HasColumnName("label").HasMaxLength(PriceRule.LabelMaxLength).IsRequired();
        builder.Property(rule => rule.RoomId).HasColumnName("room_id");
        builder.Property(rule => rule.WeekdayMask).HasColumnName("weekday_mask");
        builder.Property(rule => rule.StartLocal).HasColumnName("start_local");
        builder.Property(rule => rule.EndLocal).HasColumnName("end_local");
        builder.Property(rule => rule.HourlyRateMinor).HasColumnName("hourly_rate_minor");
        builder.Ignore(rule => rule.Weekdays);

        // Rule order is part of the price: two rules cannot share a position.
        builder.HasIndex(rule => new { rule.VenueId, rule.Position })
            .IsUnique()
            .HasDatabaseName("ux_price_rules_venue_id_position");

        // A rule for a room the host removes goes with it.
        builder.HasOne<Room>()
            .WithMany()
            .HasForeignKey(rule => rule.RoomId)
            .HasConstraintName("fk_price_rules_rooms_room_id")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(rule => rule.RoomId).HasDatabaseName("ix_price_rules_room_id");
    }
}
