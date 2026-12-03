namespace CampusGuard.Core.Domain.Entities;

/// <summary>Operator grouping only; observations may involve different people.</summary>
public sealed record ObservationAlertGroup(int AlertId, string CameraId, string Category,
    DateTime OpenedUtc, DateTime FirstObservedUtc, DateTime LatestObservedUtc, int ObservationCount, string CameraKey);

public sealed record ObservationAlertAdmission(int AlertId, bool Created);

public sealed record AlertObservation(int AccessLogId, DateTime TimestampUtc,
    string? SnapshotFile, int? UnknownPersonId, string Category, string Decision, string? ClipFile = null);
