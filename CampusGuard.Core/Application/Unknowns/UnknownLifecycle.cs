namespace CampusGuard.Core.Application.Unknowns;

/// <summary>
/// The unknown-face review lifecycle, as pure rules (same style as
/// DoorAccessPolicy / VisitorWorkflow so it is exhaustively tested):
///
///   New ──Flag──> Flagged        (suspicious - keep prominent)
///   New/Flagged ──Dismiss──> Dismissed   (glare, false positive, one-off)
///   Flagged ──Unflag──> New
///   Dismissed ──Reopen──> New
///   any non-Enrolled ──Enroll──> Enrolled (identity created in Persons)
///
/// One record = ONE camera sighting. Automatic re-identification
/// (grouping repeat sightings of the same stranger by face embedding)
/// is future work and is not claimed - SeenCount stays 1 until that
/// lands.
/// </summary>
public static class UnknownLifecycle
{
    public const string New = "New";
    public const string Dismissed = "Dismissed";
    public const string Flagged = "Flagged";
    public const string Enrolled = "Enrolled";

    public static bool CanDismiss(string status) => status is New or Flagged;

    public static bool CanFlag(string status) => status == New;

    public static bool CanUnflag(string status) => status == Flagged;

    public static bool CanReopen(string status) => status == Dismissed;

    public static bool CanMarkEnrolled(string status) => status != Enrolled;
}
