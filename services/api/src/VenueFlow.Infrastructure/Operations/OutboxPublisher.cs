using Microsoft.Extensions.Logging;

namespace VenueFlow.Infrastructure.Operations;

/// <summary>One outbox event as handed to a publisher. <see cref="Payload"/> holds ids and amounts only.</summary>
public sealed record OutboxMessage(
    Guid Id,
    string Type,
    string AggregateType,
    Guid AggregateId,
    string Payload,
    DateTimeOffset OccurredAtUtc,
    int Attempt);

/// <summary>
/// Delivers outbox events somewhere outside the database. Delivery is at least
/// once: an event can arrive again after a crash between delivery and commit,
/// so receivers de-duplicate on <see cref="OutboxMessage.Id"/>.
/// </summary>
public interface IOutboxPublisher
{
    Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken);
}

/// <summary>
/// A delivery that failed for a known reason. <see cref="Code"/> is stored on
/// the event (<c>last_error_code</c>), so it must be short and contain no data.
/// </summary>
public sealed class OutboxPublishException(string code, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public string Code { get; } = code;
}

/// <summary>
/// The default publisher until notification delivery exists: writes one log line
/// per event (type and ids only, never the payload) and succeeds.
/// </summary>
public sealed partial class LoggingOutboxPublisher(ILogger<LoggingOutboxPublisher> logger) : IOutboxPublisher
{
    public Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        Published(logger, message.Type, message.Id, message.AggregateType, message.AggregateId, message.Attempt);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Outbox event {Type} {EventId} for {AggregateType} {AggregateId} published (attempt {Attempt}).")]
    private static partial void Published(ILogger logger, string type, Guid eventId, string aggregateType, Guid aggregateId, int attempt);
}
