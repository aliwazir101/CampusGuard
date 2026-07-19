namespace CampusGuard.Core.Application.Visitors;

/// <summary>
/// The visitor lifecycle, as pure rules (mirrors DoorAccessPolicy /
/// CredentialPolicy style so it is exhaustively unit-tested):
///
///   Expected  --CheckIn-->  Checked In  --CheckOut-->  Checked Out
///
/// A visitor registered at the desk with "check in now" starts directly
/// at Checked In. There is no automated approval step - registration at
/// the reception desk IS the manual authorization, recorded with the
/// operator's username in the audit trail. Status strings keep the
/// human-readable spacing the dashboard has always displayed.
/// </summary>
public static class VisitorWorkflow
{
    public const string Expected = "Expected";
    public const string CheckedIn = "Checked In";
    public const string CheckedOut = "Checked Out";

    public static bool CanCheckIn(string status) => status == Expected;

    public static bool CanCheckOut(string status) => status == CheckedIn;

    /// <summary>
    /// Pass ids are short, date-stamped and human-readable for the
    /// reception desk: VIS-yyMMdd-NNNN.
    /// </summary>
    public static string BuildPassId(DateTime nowLocal, int fourDigits)
        => $"VIS-{nowLocal:yyMMdd}-{fourDigits:D4}";
}
