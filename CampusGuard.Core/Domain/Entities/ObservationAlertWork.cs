using CampusGuard.Core.Domain.Common;

namespace CampusGuard.Core.Domain.Entities;

/// <summary>Versioned, immutable alert policy captured at the observation commit.</summary>
public sealed record ObservationAlertIntent(int Version, int AccessLogId, DateTime ObservedUtc,
    string CameraSource, string CameraKey, string Category, string Message, string AlertLevel, bool IsSimulated)
{
    public const string WorkType = "ObservationAlertAdmission/v1";
    public const int MaxAttempts = 8;
    public static TimeSpan Backoff(int attempt) => TimeSpan.FromSeconds(Math.Min(300, 5 * (1 << Math.Clamp(attempt - 1, 0, 6))));

    public static ObservationAlertIntent Capture(AccessLog log, Alert alert, string category, string? runtimeKey) =>
        new(1, log.Id, log.TimestampUtc.ToUniversalTime(), alert.AlertSource,
            ObservationAlertPolicy.CameraKey(alert.AlertSource, runtimeKey), category, alert.Message, alert.AlertLevel, log.IsSimulated);

    public void Validate(AccessLog log)
    {
        if (Version != 1 || IsSimulated || log.IsSimulated || AccessLogId != log.Id ||
            CameraSource != log.CameraId || ObservedUtc != log.TimestampUtc.ToUniversalTime() ||
            Category != ObservationAlertPolicy.CategoryFor(log) ||
            Category is not (ObservationAlertPolicy.Unknown or ObservationAlertPolicy.Review) ||
            CameraKey != ObservationAlertPolicy.CameraKey(CameraSource, CameraKey) ||
            string.IsNullOrWhiteSpace(Message) || string.IsNullOrWhiteSpace(AlertLevel))
            throw new ArgumentException("Invalid observation alert intent.");
    }
}

public sealed record ObservationAlertWorkTicket(int AccessLogId, Guid WorkId);

/// <summary>Inspectable retry metadata; failures contain safe codes, never exception payloads.</summary>
public sealed record ObservationAlertWork(Guid Id, int AccessLogId, string State, int Attempts,
    DateTime? NextAttemptUtc, string? FailureCode, int? AlertId, DateTime CreatedUtc, DateTime? CompletedUtc);

public sealed record ObservationAlertWorkResult(string State, bool Attempted, int? AlertId = null);
