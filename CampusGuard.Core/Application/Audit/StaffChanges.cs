using System.Text.RegularExpressions;
using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Audit.Queries;

namespace CampusGuard.Core.Application.Audit;

/// <summary>
/// One audit row in plain words: "<c>Who</c> <c>Before</c><c>Subject</c><c>After</c>".
/// The page prints the subject in bold.
/// </summary>
public sealed record StaffChange(DateTime WhenLocal, string Who, string Before, string Subject, string After)
{
    public string Text => $"{Who} {Before}{Subject}{After}";
}

/// <summary>
/// UI-4 (owner's answer a): the audit log as "recent changes by staff".
/// <para>
/// <see cref="AuditText"/> bounds and formats rows when they are WRITTEN; this
/// reads them. Pure: it knows the action names the writers use today and
/// falls back to the action's own words plus the target, so a new action is
/// never dropped or guessed at. The stored Details are not shown here: the
/// audit log page has them.
/// </para>
/// <para>
/// Not a change by staff, and left out: sign-in and sign-out, refused
/// requests, and rows a device or the system wrote (door commands, visitor
/// pass scans, the retention sweep, seeding).
/// </para>
/// </summary>
public static partial class StaffChanges
{
    /// <summary>The newest <paramref name="count"/> changes by staff, newest first.</summary>
    public static List<StaffChange> Newest(IEnumerable<AuditEntryDto> entries, int count) => entries
        .Where(IsStaffChange)
        .OrderByDescending(entry => entry.TimestampLocal)
        .ThenByDescending(entry => entry.Id)
        .Take(count)
        .Select(Read)
        .ToList();

    public static bool IsStaffChange(AuditEntryDto entry)
    {
        string who = (entry.Username ?? "").Trim();
        if (who.Length == 0 ||
            who.Equals("system", StringComparison.OrdinalIgnoreCase) ||
            who.StartsWith("unknown#", StringComparison.Ordinal))
            return false;

        string action = (entry.Action ?? "").Trim();
        return action.Length > 0 &&
               !NotAChange.Contains(action) &&
               !NotAChangePrefixes.Any(prefix => action.StartsWith(prefix, StringComparison.Ordinal));
    }

    public static StaffChange Read(AuditEntryDto entry)
    {
        string who = (entry.Username ?? "").Trim();
        string action = (entry.Action ?? "").Trim();
        string target = (entry.Target ?? "").Trim();
        string person = PersonName(target);
        string device = ActivityDevices.DisplayName(target);

        StaffChange Say(string before, string subject, string after = "") =>
            new(entry.TimestampLocal, who, before, subject, after);

        return action switch
        {
            "PersonEnrolled" => Say("enrolled ", person),
            "PhotosAdded" => Say("added photos to ", person),
            AuditActions.CameraTemplateAdded => Say("added a camera photo to ", person),
            AuditActions.CameraTemplateReplaced => Say("replaced a camera photo of ", person),
            AuditActions.CameraTemplateRemoved => Say("removed a camera photo of ", person),
            "EnrollmentScreeningOverridden" or "EnrollmentScreeningOverrideFile" =>
                Say("enrolled ", person, " after overriding the photo check"),

            "UnknownEnrolled" => Say("marked ", UnknownFace(target), " as enrolled"),
            "UnknownFlagged" => Say("flagged ", UnknownFace(target)),
            "UnknownUnflagged" => Say("removed the flag from ", UnknownFace(target)),
            "UnknownDismissed" => Say("dismissed ", UnknownFace(target)),
            "UnknownReopened" => Say("reopened ", UnknownFace(target)),

            AuditActions.AlertAcknowledged => Say("acknowledged ", Numbered(target)),
            AuditActions.AlertRuleUpdated => Say("changed the alert rule ", target),
            AuditActions.AlertRuleEnabled => Say("turned on the alert rule ", target),
            AuditActions.AlertRuleDisabled => Say("turned off the alert rule ", target),

            "UserCreated" => Say("created the account ", target),
            "UserUpdated" => Say("changed the account ", target),
            "UserDeleted" => Say("deleted the account ", target),
            AuditActions.UserRoleChanged => Say("changed the role of ", target),
            AuditActions.UserActivated => Say("turned on the account ", target),
            AuditActions.UserDeactivated => Say("turned off the account ", target),
            "ScopeChanged" => Say("changed what ", target, " can see"),
            AuditActions.PasswordChanged => string.Equals(who, target, StringComparison.OrdinalIgnoreCase) || target.Length == 0
                ? Say("changed their own password", "")
                : Say("changed the password of ", target),
            AuditActions.AdminPasswordReset => Say("reset the password of ", target),

            "CameraCreated" => Say("added the camera ", device),
            "CameraUpdated" => Say("changed the camera ", device),
            "CameraDeleted" => Say("deleted the camera ", device),

            "AccessProfileCreated" => Say("added the access profile ", target),
            "AccessProfileUpdated" => Say("changed the access profile ", target),
            "AccessProfileDeleted" => Say("deleted the access profile ", target),
            "RestrictedAreaCreated" => Say("added the restricted area ", target),
            "RestrictedAreaUpdated" => Say("changed the restricted area ", target),
            "RestrictedAreaDeleted" => Say("deleted the restricted area ", target),

            "CredentialCreated" => Say("added the card or tag ", target),
            "CredentialUpdated" => Say("changed the card or tag ", target),
            "CredentialDeleted" => Say("deleted the card or tag ", target),

            "IncidentCreated" => Say("opened incident ", Numbered(target)),
            "IncidentUpdated" => Say("updated incident ", Numbered(target)),
            "IncidentNoteAdded" => Say("added a note to incident ", Numbered(target)),
            AuditActions.IncidentLinked => Say("linked a record to incident ", Numbered(target)),
            "IncidentEvidenceHeld" => Say("put the evidence of incident ", Numbered(target), " on hold"),
            "IncidentEvidenceReleased" => Say("released the evidence hold of incident ", Numbered(target)),
            AuditActions.EvidenceHoldRefreshed => Say("refreshed the evidence hold of ", Numbered(target)),

            "PlateWatchAdded" => Say("added plate ", Plate(target), " to the watchlist"),
            "PlateWatchRemoved" => Say("took plate ", Plate(target), " off the watchlist"),
            "RegisteredVehicleCreated" => Say("registered a vehicle", ""),
            "RegisteredVehicleUpdated" => Say("changed a registered vehicle", ""),
            "RegisteredVehicleStatusChanged" => Say("changed the status of a registered vehicle", ""),

            "VisitorRequestCreated" => Say("registered a visitor, pass ", target),
            "VisitorApproved" => Say("approved visitor pass ", target),
            "VisitorApprovedAndCheckedIn" => Say("approved and checked in visitor pass ", target),
            "VisitorCheckedIn" => Say("checked in visitor pass ", target),
            "VisitorCheckedOut" => Say("checked out visitor pass ", target),
            "VisitorRejected" => Say("rejected visitor pass ", target),
            "VisitorPassRevoked" => Say("revoked visitor pass ", target),

            // An action nobody wrote a sentence for: its own words, and the target as stored.
            _ => Say(Words(action) + (target.Length > 0 ? ": " : ""), target)
        };
    }

    /// <summary>"IncidentNoteAdded" -> "incident note added".</summary>
    public static string Words(string action) =>
        CapitalInside().Replace(action ?? "", " $1").Trim().ToLowerInvariant();

    // Sign-in, refusals, and what a device or the system did.
    private static readonly HashSet<string> NotAChange = new(StringComparer.Ordinal)
    {
        "LoginSucceeded", "LoginFailed", "LoginBlocked",
        AuditActions.Logout, AuditActions.AccessDenied, AuditActions.SessionRevoked,
        AuditActions.PasswordChangeFailed, AuditActions.PasswordChangeRequired,
        AuditActions.DefaultAdminSeeded, AuditActions.InitialAdminPasswordFileRemoved,
        AuditActions.AlertRulesSeeded, AuditActions.CameraCredentialsMigrated,
        AuditActions.CameraTemplateRejected,
        "AccessProfileDenied", "AccessProfileActivationBlocked", "AccessProfileDefaultDenyActivated",
        "AccessConfigurationFailedClosed", "RestrictedAreaEnforcementDegraded",
        "DoorOpened", "DoorOpenFailed",
        "VisitorPassScanDenied", "VisitorPassAccessGranted", "VisitorPassAccessDoorFailed",
        "VisitorDoorOpened", "VisitorDoorOpenFailed", "VisitorPassExpired",
        "EnrollmentPhotoValidationBlocked", "EnrollmentScreening", "EnrollmentScreeningBlocked",
        "EnrollmentScreeningSkipped", "EnrollmentScreeningUnavailableBlocked", "EnrollmentScreeningWarned",
        "PersonNotFound", "PlateWatchImported"
    };

    private static readonly string[] NotAChangePrefixes = ["Retention", "DoorCommand", "AccessCorrelation"];

    /// <summary>"PersonId 12: Sana Malik" -> "Sana Malik"; "PersonId 12" -> "person no. 12".</summary>
    private static string PersonName(string target)
    {
        var match = PersonTarget().Match(target);
        if (!match.Success) return target;
        string name = match.Groups["name"].Value.Trim();
        return name.Length > 0 ? name : "person no. " + match.Groups["id"].Value;
    }

    /// <summary>"unknown#5" -> "unknown face no. 5".</summary>
    private static string UnknownFace(string target)
    {
        var match = UnknownTarget().Match(target);
        return match.Success ? "unknown face no. " + match.Groups["id"].Value : "an unknown face";
    }

    /// <summary>"alert #5" -> "alert no. 5"; an incident number stays as it is.</summary>
    private static string Numbered(string target) => target.Replace(" #", " no. ", StringComparison.Ordinal);

    /// <summary>"plate:ABC123" -> "ABC123".</summary>
    private static string Plate(string target) =>
        target.StartsWith("plate:", StringComparison.OrdinalIgnoreCase) ? target["plate:".Length..] : target;

    [GeneratedRegex(@"^PersonId\s+(?<id>\d+)(?::\s*(?<name>.*))?$", RegexOptions.CultureInvariant)]
    private static partial Regex PersonTarget();

    [GeneratedRegex(@"^unknown#(?<id>\d+)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex UnknownTarget();

    [GeneratedRegex(@"(?<=[a-z0-9])([A-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex CapitalInside();
}
