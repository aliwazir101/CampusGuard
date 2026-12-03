namespace CampusGuard.Core.Domain.Entities;

/// <summary>Stable identity for one prepared observation, not a physical person.</summary>
public sealed class RecognitionObservationContext(Guid eventId, DateTime observedUtc, Func<bool> isCurrent)
{
    public Guid EventId { get; } = eventId;
    public DateTime ObservedUtc { get; } = observedUtc;
    public Func<bool> IsCurrent { get; } = isCurrent;
    public bool IsRetry { get; set; }
    // Kept by the bounded worker reservation queue. Never re-create evidence or
    // re-evaluate mutable restricted-area policy when retrying this payload.
    public AccessLog? PreparedLog { get; set; }
    public ObservationAlertIntent? PreparedIntent { get; set; }
}

public sealed record RecognitionObservationSaveResult(int AccessLogId, bool Inserted, Guid? AlertWorkId);
