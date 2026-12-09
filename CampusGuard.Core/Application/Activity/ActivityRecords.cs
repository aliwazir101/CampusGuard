using CampusGuard.Core.Application.CameraMatches;

namespace CampusGuard.Core.Application.Activity;

/// <summary>The two panels of the All activity page. Every record is in exactly one.</summary>
public enum ActivityPanelKind
{
    /// <summary>What cameras and ANPR saw. Nothing was opened.</summary>
    Observations,

    /// <summary>Formal entries, exits and denials (terminals, card readers, barriers).</summary>
    Access
}

/// <summary>Who or what a record is about.</summary>
public enum ActivitySubjectKind
{
    Person,
    Unknown,
    IdentityUnverified,
    Vehicle
}

/// <summary>The plain outcome of a record, in an operator's words.</summary>
public enum ActivityOutcome
{
    Recognised,
    UnknownPerson,
    Watchlist,
    IdentityUnverified,
    NeedsReview,
    AuthorityRevoked,
    EntryGranted,
    Exit,
    Denied,
    PlateRead,
    WatchlistPlate
}

/// <summary>
/// The outcome words and the rules that choose them. Face observations go
/// through <see cref="CameraMatchOutcome.Classify"/> (the Camera sightings
/// rule: the persisted outcome, never a similarity threshold); access rows
/// read the stored decision and direction; plate rows the stored category.
/// </summary>
public static class ActivityOutcomes
{
    public static string Label(ActivityOutcome outcome) => outcome switch
    {
        ActivityOutcome.Recognised => "Recognised",
        ActivityOutcome.UnknownPerson => "Unknown person",
        ActivityOutcome.Watchlist => "Watchlist",
        ActivityOutcome.IdentityUnverified => "Identity unverified",
        ActivityOutcome.AuthorityRevoked => "Authority revoked",
        ActivityOutcome.EntryGranted => "Entry granted",
        ActivityOutcome.Exit => "Exit",
        ActivityOutcome.Denied => "Denied",
        ActivityOutcome.PlateRead => "Plate read",
        ActivityOutcome.WatchlistPlate => "Watchlist plate",
        _ => "Needs review"
    };

    public static ActivityOutcome FromCameraMatch(CameraMatchOutcomeKind kind) => kind switch
    {
        CameraMatchOutcomeKind.Historical => ActivityOutcome.AuthorityRevoked,
        CameraMatchOutcomeKind.Watchlist => ActivityOutcome.Watchlist,
        CameraMatchOutcomeKind.CoverageReview => ActivityOutcome.IdentityUnverified,
        CameraMatchOutcomeKind.NoMatch => ActivityOutcome.UnknownPerson,
        CameraMatchOutcomeKind.Matched => ActivityOutcome.Recognised,
        CameraMatchOutcomeKind.Verified => ActivityOutcome.Recognised,
        _ => ActivityOutcome.NeedsReview   // Rejected, ManualReview, LivenessFailed, Unclassified
    };

    /// <summary>A formal access transaction: the stored decision, then the direction.</summary>
    public static ActivityOutcome FromAccess(string? decision, string? direction)
    {
        if (Is(decision, "Reject")) return ActivityOutcome.Denied;
        if (!Is(decision, "Grant")) return ActivityOutcome.NeedsReview;
        return Is(direction, "Exit") ? ActivityOutcome.Exit : ActivityOutcome.EntryGranted;
    }

    public static ActivityOutcome FromPlate(string? category) =>
        Is(category, "Blacklist") ? ActivityOutcome.WatchlistPlate : ActivityOutcome.PlateRead;

    private static bool Is(string? value, string expected) =>
        string.Equals(value?.Trim(), expected, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// UI-2: one record of the All activity page, from either stream (an access
/// log or a plate event), with what a card needs and nothing more. No CNIC,
/// date of birth or address: those are not in these rows.
/// </summary>
/// <param name="Key">Stable key: <c>F{id}</c> for access logs, <c>V{id}</c> for plate events.</param>
/// <param name="RowId">The row's id in its own table.</param>
/// <param name="DeviceName">The device's display name (no "[...]" metadata).</param>
/// <param name="SourceDeviceId">The raw camera or reader id as stored (scope and filters).</param>
/// <param name="DisplayName">Person name, "Unknown person", "Identity unverified", or the plate text.</param>
/// <param name="Decision">The stored decision. Shown to an Admin only.</param>
/// <param name="EvidenceFile">
/// Snapshot (<c>/snapshots/{name}</c>) or crop (<c>/plate-snapshots/{name}</c>)
/// file name; null when none was saved, the evidence expired, or the name is
/// not one the route serves.
/// </param>
/// <param name="AuthorityRevoked">A camera observation whose access authority was revoked later.</param>
/// <param name="IsWatchlist">The stored category is Blacklist.</param>
/// <param name="MatchScore">The stored face similarity; null for plates. Shown to an Admin only, never on a card.</param>
public sealed record ActivityRecordDto(
    string Key,
    int RowId,
    DateTime TimestampLocal,
    ActivityPanelKind Panel,
    ActivityDeviceKind DeviceKind,
    string DeviceName,
    string SourceDeviceId,
    ActivitySubjectKind SubjectKind,
    string DisplayName,
    int? PersonId,
    string RegistrationNo,
    string PersonType,
    string Direction,
    string Decision,
    string Category,
    ActivityOutcome Outcome,
    string? EvidenceFile,
    int? RelatedEventId,
    bool IsSimulated,
    bool AuthorityRevoked,
    bool IsWatchlist,
    double? MatchScore)
{
    /// <summary>The outcome in an operator's words ("Recognised", "Entry granted" ...).</summary>
    public string OutcomeLabel => ActivityOutcomes.Label(Outcome);

    /// <summary>True for an access-log record (a person), false for a plate event.</summary>
    public bool IsFaceRecord => SubjectKind != ActivitySubjectKind.Vehicle;
}
