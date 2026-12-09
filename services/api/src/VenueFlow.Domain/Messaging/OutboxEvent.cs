namespace VenueFlow.Domain.Messaging;

/// <summary>
/// A domain event written in the same transaction as the change it describes,
/// so it exists if and only if the change committed. A dispatcher (not built
/// yet) reads undispatched rows and publishes them; consumers de-duplicate on
/// <see cref="Id"/>. One event per (<see cref="Type"/>, <see cref="AggregateId"/>)
/// is enforced by the database, so a retried transaction cannot emit twice.
/// </summary>
public sealed class OutboxEvent
{
    public const int TypeMaxLength = 64;

    public const string BookingConfirmed = "booking.confirmed";

    public const string BookingCancelled = "booking.cancelled";

    public const string BookingCheckedIn = "booking.checked_in";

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
        };
    }
}
