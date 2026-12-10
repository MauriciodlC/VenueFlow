using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using VenueFlow.Domain.Messaging;

namespace VenueFlow.Infrastructure.Persistence.Configurations;

internal sealed class OutboxEventConfiguration : IEntityTypeConfiguration<OutboxEvent>
{
    public void Configure(EntityTypeBuilder<OutboxEvent> builder)
    {
        builder.ToTable("outbox_events", table =>
        {
            table.HasCheckConstraint("ck_outbox_events_attempts", "attempts >= 0");
            table.HasCheckConstraint("ck_outbox_events_dispatched", "dispatched_at_utc IS NULL OR dispatched_at_utc >= occurred_at_utc");
            table.HasCheckConstraint("ck_outbox_events_failed", "failed_at_utc IS NULL OR (failed_at_utc >= occurred_at_utc AND last_error_code IS NOT NULL)");
            table.HasCheckConstraint("ck_outbox_events_settled_once", "dispatched_at_utc IS NULL OR failed_at_utc IS NULL");
            table.HasCheckConstraint("ck_outbox_events_next_attempt", "next_attempt_at_utc >= occurred_at_utc");
        });

        builder.HasKey(item => item.Id).HasName("pk_outbox_events");
        builder.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(item => item.Type).HasColumnName("type").HasMaxLength(OutboxEvent.TypeMaxLength).IsRequired();
        builder.Property(item => item.AggregateType).HasColumnName("aggregate_type").HasMaxLength(OutboxEvent.TypeMaxLength).IsRequired();
        builder.Property(item => item.AggregateId).HasColumnName("aggregate_id");
        builder.Property(item => item.Payload).HasColumnName("payload").HasColumnType("jsonb").IsRequired();
        builder.Property(item => item.OccurredAtUtc).HasColumnName("occurred_at_utc");
        builder.Property(item => item.DispatchedAtUtc).HasColumnName("dispatched_at_utc");
        builder.Property(item => item.Attempts).HasColumnName("attempts");
        builder.Property(item => item.NextAttemptAtUtc).HasColumnName("next_attempt_at_utc");
        builder.Property(item => item.LastErrorCode).HasColumnName("last_error_code").HasMaxLength(OutboxEvent.ErrorCodeMaxLength);
        builder.Property(item => item.FailedAtUtc).HasColumnName("failed_at_utc");
        builder.Ignore(item => item.IsPending);

        // Exactly one event of a type per aggregate (one booking.confirmed per booking).
        builder.HasIndex(item => new { item.Type, item.AggregateId })
            .IsUnique()
            .HasDatabaseName("ux_outbox_events_type_aggregate_id");

        // The relay claims the events that are due, earliest first.
        builder.HasIndex(item => item.NextAttemptAtUtc)
            .HasFilter("dispatched_at_utc IS NULL AND failed_at_utc IS NULL")
            .HasDatabaseName("ix_outbox_events_pending");
    }
}
