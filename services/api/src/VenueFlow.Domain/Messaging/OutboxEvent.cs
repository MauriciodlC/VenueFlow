namespace VenueFlow.Domain.Messaging;

/// <summary>
/// A domain event written in the same transaction as the change it describes,
/// so it exists if and only if the change committed. The outbox relay reads
/// due rows and publishes them at least once; consumers de-duplicate on
/// <see cref="Id"/>. A failed delivery is retried after a growing delay until
/// <see cref="OutboxRetryPolicy.MaxAttempts"/>, then parked as failed. One event per (<see cref="Type"/>, <see cref="AggregateId"/>)
/// is enforced by the database, so a retried transaction cannot emit twice.
/// </summary>
public sealed class OutboxEvent
{
    public const int TypeMaxLength = 64;

    public const int ErrorCodeMaxLength = 64;

    public const string BookingConfirmed = "booking.confirmed";

    public const string BookingCancelled = "booking.cancelled";

    public const string BookingCheckedIn = "booking.checked_in";

    /// <summary>Freed seats were offered to a waitlist entry and are held for it.</summary>
    public const string WaitlistOfferMade = "waitlist.offer_made";

    private OutboxEvent()
    {
        // Used by EF Core.
    }

    public Guid Id { get; private set; }

    public string Type { get; private set; } = string.Empty;

    public string AggregateType { get; private set; } = string.Empty;

    public Guid AggregateId { get; private set; }

    /// <summary>JSON payload. Ids and amounts only: no emails, names or free text.</summary>
    public string Payload { get; private set; } = "{}";

    public DateTimeOffset OccurredAtUtc { get; private set; }

    public DateTimeOffset? DispatchedAtUtc { get; private set; }

    public int Attempts { get; private set; }

    /// <summary>Earliest moment the relay may try (again). Equals the occurrence time for a new event.</summary>
    public DateTimeOffset NextAttemptAtUtc { get; private set; }

    /// <summary>Short code of the last failed delivery (never a message or payload).</summary>
    public string? LastErrorCode { get; private set; }

    /// <summary>When the relay gave up after the last allowed attempt.</summary>
    public DateTimeOffset? FailedAtUtc { get; private set; }

    /// <summary>True while the relay should still deliver the event.</summary>
    public bool IsPending => DispatchedAtUtc is null && FailedAtUtc is null;

    /// <summary>True when the relay may deliver the event at <paramref name="now"/>.</summary>
    public bool IsDueAt(DateTimeOffset now) => IsPending && NextAttemptAtUtc <= now;

    public static OutboxEvent Create(Guid id, string type, string aggregateType, Guid aggregateId, string payload, DateTimeOffset occurredAt)
    {
        if (id == Guid.Empty || aggregateId == Guid.Empty)
        {
            throw new DomainException("outbox_reference_required", "An outbox event needs an id and an aggregate.");
        }

        if (string.IsNullOrWhiteSpace(type) || type.Length > TypeMaxLength
            || string.IsNullOrWhiteSpace(aggregateType) || aggregateType.Length > TypeMaxLength)
        {
            throw new DomainException("outbox_type_invalid", "An outbox event needs a type and an aggregate type.");
        }

        return new OutboxEvent
        {
            Id = id,
            Type = type,
            AggregateType = aggregateType,
            AggregateId = aggregateId,
            Payload = string.IsNullOrWhiteSpace(payload) ? "{}" : payload,
            OccurredAtUtc = occurredAt.ToUniversalTime(),
            NextAttemptAtUtc = occurredAt.ToUniversalTime(),
        };
    }

    /// <summary>Records a successful delivery. Returns false (and changes nothing) unless the event was pending.</summary>
    public bool MarkDispatched(DateTimeOffset now)
    {
        if (!IsPending)
        {
            return false;
        }

        Attempts++;
        DispatchedAtUtc = Latest(now, OccurredAtUtc);
        LastErrorCode = null;
        return true;
    }

    /// <summary>
    /// Records a failed delivery: the next attempt waits <see cref="OutboxRetryPolicy.DelayAfter"/>,
    /// and after the last allowed attempt the event is parked as failed. Returns true when it was parked.
    /// </summary>
    public bool RecordFailure(DateTimeOffset now, string errorCode, OutboxRetryPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (!IsPending)
        {
            throw new DomainException("outbox_not_pending", "Only a pending outbox event can fail a delivery.");
        }

        if (string.IsNullOrWhiteSpace(errorCode) || errorCode.Length > ErrorCodeMaxLength)
        {
            throw new DomainException("outbox_error_code_invalid", "A failed delivery needs a short error code.");
        }

        var at = Latest(now, OccurredAtUtc);
        Attempts++;
        LastErrorCode = errorCode;
        if (Attempts >= policy.MaxAttempts)
        {
            FailedAtUtc = at;
            return true;
        }

        NextAttemptAtUtc = at + policy.DelayAfter(Attempts);
        return false;
    }

    // Never record a moment before the event happened (a clock step back would break the check constraints).
    private static DateTimeOffset Latest(DateTimeOffset now, DateTimeOffset occurred)
    {
        var utc = now.ToUniversalTime();
        utc = utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMicrosecond));
        return utc < occurred ? occurred : utc;
    }
}
