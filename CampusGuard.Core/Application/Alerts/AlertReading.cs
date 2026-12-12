using System.Text.RegularExpressions;
using CampusGuard.Core.Application.Activity;

namespace CampusGuard.Core.Application.Alerts;

/// <summary>How serious an alert is. The order is the list order: most serious first.</summary>
public enum AlertSeverity
{
    Critical,
    High,
    Medium,
    Low
}

/// <summary>
/// UI-3: every stored alert level, mapped once. The writers use "Critical",
/// "High", "Medium", "Low", "Warning" and "Info"; anything else is treated as
/// Medium, so an alert nobody planned for is never pushed to the bottom.
/// </summary>
public static class AlertSeverities
{
    public static AlertSeverity Of(string? level) => (level ?? "").Trim().ToLowerInvariant() switch
    {
        "critical" => AlertSeverity.Critical,
        "high" => AlertSeverity.High,
        "error" => AlertSeverity.High,
        "medium" => AlertSeverity.Medium,
        "warning" => AlertSeverity.Medium,
        "warn" => AlertSeverity.Medium,
        "low" => AlertSeverity.Low,
        "info" => AlertSeverity.Low,
        "information" => AlertSeverity.Low,
        _ => AlertSeverity.Medium
    };

    public static string Label(AlertSeverity severity) => severity switch
    {
        AlertSeverity.Critical => "Critical",
        AlertSeverity.High => "High",
        AlertSeverity.Low => "Low",
        _ => "Medium"
    };
}

/// <summary>What an alert is about, read from its stored message and source.</summary>
public enum AlertKind
{
    WatchlistFace,
    VipFace,
    RestrictedAreaPerson,
    RestrictedAreaUnknown,
    RestrictedAreaReview,
    RestrictedAreaDegraded,
    AccessConfigurationDegraded,
    CardFaceMismatch,
    InvalidCredential,
    WatchlistPlate,
    EnrolmentScreening,
    GalleryConflict,
    CameraOffline,
    CameraRestored,
    WorkerStopped,
    WorkerRestored,
    DashboardUnreachable,
    DashboardRestored,
    RecognitionDegraded,
    RecognitionRecovered,
    Other
}

/// <summary>The five kinds an operator filters by (and the icon of a list item), plus "other".</summary>
public enum AlertGroup
{
    Person,
    RestrictedArea,
    Unknown,
    Plate,
    Device,
    Other
}

/// <summary>One labelled fact of an alert ("Camera", "Main Gate").</summary>
public sealed record AlertFact(string Label, string Value);

/// <summary>
/// A stored alert in an operator's words.
/// </summary>
/// <param name="Title">Short, with the name or plate that matters. Never a cut camera name.</param>
/// <param name="Sentence">What happened, with every useful fact of the stored message.</param>
/// <param name="Where">The device's display name, or the service ("Vision Worker").</param>
/// <param name="Facts">Only facts the stored message really has.</param>
/// <param name="AdminDetails">Raw scores, distances and internal ids, and the stored message itself. Admin only.</param>
/// <param name="IsTest">The message carries the TEST marker.</param>
public sealed record AlertReading(
    AlertKind Kind,
    AlertGroup Group,
    AlertSeverity Severity,
    string Title,
    string Sentence,
    string Where,
    IReadOnlyList<AlertFact> Facts,
    IReadOnlyList<AlertFact> AdminDetails,
    bool IsTest)
{
    /// <summary>A problem that has already ended: nothing to fix, only to acknowledge.</summary>
    public bool IsAllClear => Kind is AlertKind.CameraRestored or AlertKind.WorkerRestored
        or AlertKind.DashboardRestored or AlertKind.RecognitionRecovered;

    /// <summary>WATCH-1: a watchlist face or plate. Read from the stored message only; nothing is raised or changed.</summary>
    public bool IsWatchlist => Kind is AlertKind.WatchlistFace or AlertKind.WatchlistPlate;
}

/// <summary>
/// UI-3: turns a stored alert (message, source, level) into plain words.
/// <para>
/// Pure and total: every message the writers produce today has its own
/// pattern, and anything else falls back to the stored text with the camera
/// metadata, the health marker, raw scores and internal ids taken out. The
/// stored message is never changed; an Admin still reads it in the details.
/// </para>
/// </summary>
public static partial class AlertReader
{
    public const string TestMarker = "[TEST] ";
    public const string StoredMessageLabel = "Stored message";
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.Singleline;

    public static AlertReading Read(AlertDto alert) => Read(alert.Message, alert.AlertSource, alert.AlertLevel);

    public static AlertReading Read(string? message, string? source, string? level)
    {
        string stored = (message ?? "").Trim();
        var severity = AlertSeverities.Of(level);
        string sourceName = string.IsNullOrWhiteSpace(source) ? "" : ActivityDevices.DisplayName(source);

        bool isTest = stored.StartsWith(TestMarker, StringComparison.Ordinal);
        string text = StripCameraMetadata(HealthMarker().Replace(isTest ? stored[TestMarker.Length..] : stored, "")).Trim();

        var draft = Match(text, source ?? "", sourceName);

        var admin = new List<AlertFact>(draft.Admin);
        if (stored.Length > 0)
            admin.Add(new AlertFact(StoredMessageLabel, stored));

        return new AlertReading(
            draft.Kind, GroupOf(draft.Kind), severity,
            draft.Title, draft.Sentence,
            string.IsNullOrWhiteSpace(draft.Where) ? (sourceName.Length > 0 ? sourceName : "Source not recorded") : draft.Where,
            draft.Facts.Where(fact => !string.IsNullOrWhiteSpace(fact.Value)).ToList(),
            admin.Where(fact => !string.IsNullOrWhiteSpace(fact.Value)).ToList(),
            isTest);
    }

    public static AlertGroup GroupOf(AlertKind kind) => kind switch
    {
        AlertKind.WatchlistFace or AlertKind.VipFace or AlertKind.CardFaceMismatch or AlertKind.InvalidCredential
            or AlertKind.EnrolmentScreening or AlertKind.GalleryConflict => AlertGroup.Person,
        AlertKind.RestrictedAreaPerson or AlertKind.RestrictedAreaDegraded => AlertGroup.RestrictedArea,
        AlertKind.RestrictedAreaUnknown or AlertKind.RestrictedAreaReview => AlertGroup.Unknown,
        AlertKind.WatchlistPlate => AlertGroup.Plate,
        AlertKind.CameraOffline or AlertKind.CameraRestored or AlertKind.WorkerStopped or AlertKind.WorkerRestored
            or AlertKind.DashboardUnreachable or AlertKind.DashboardRestored or AlertKind.RecognitionDegraded
            or AlertKind.RecognitionRecovered or AlertKind.AccessConfigurationDegraded => AlertGroup.Device,
        _ => AlertGroup.Other
    };

    /// <summary>
    /// Takes the "[Group: ... | Bldg: ...]" part out of every camera name in a
    /// text. The health marker "[health:...]" is not camera metadata.
    /// </summary>
    public static string StripCameraMetadata(string? text) =>
        string.IsNullOrEmpty(text) ? "" : CameraMetadata().Replace(text, "");

    /// <summary>
    /// A stored text without what an operator cannot use: internal person
    /// ids, raw scores, edit distances and machine timestamps.
    /// </summary>
    public static string Scrub(string? text)
    {
        string value = StripCameraMetadata(HealthMarker().Replace(text ?? "", ""));
        value = PersonIdWithCategory().Replace(value, " (${category})");
        value = PersonIdAlone().Replace(value, "");
        value = EditDistance().Replace(value, "");
        value = ScoreWord().Replace(value, "");
        value = AtScore().Replace(value, "");
        value = ObservedAt().Replace(value, "");
        return Spaces().Replace(value, " ").Replace(" .", ".").Replace(" ,", ",").Trim();
    }

    // ---- the patterns ----------------------------------------------------

    private sealed record Draft(
        AlertKind Kind, string Title, string Sentence, string Where,
        IReadOnlyList<AlertFact> Facts, IReadOnlyList<AlertFact> Admin);

    private static Draft Make(AlertKind kind, string title, string sentence, string where,
        AlertFact[]? facts = null, AlertFact[]? admin = null) =>
        new(kind, title, sentence, where, facts ?? [], admin ?? []);

    private static AlertFact Fact(string label, string value) => new(label, value.Trim());

    private static Draft Match(string text, string source, string sourceName)
    {
        Match m;

        if ((m = BlacklistFace().Match(text)).Success)
        {
            string name = G(m, "name"), camera = G(m, "camera");
            return Make(AlertKind.WatchlistFace, $"Watchlist match: {name}",
                $"{name} is on the watchlist and was seen at {camera}.", camera,
                [Fact("Person", name), Fact("List", "Watchlist"), Fact("Camera", camera)]);
        }

        if ((m = VipFace().Match(text)).Success)
        {
            string name = G(m, "name"), camera = G(m, "camera");
            return Make(AlertKind.VipFace, $"VIP seen: {name}",
                $"{name} is on the VIP list and was seen at {camera}.", camera,
                [Fact("Person", name), Fact("List", "VIP"), Fact("Camera", camera)]);
        }

        if ((m = RestrictedViolation().Match(text)).Success)
        {
            string who = G(m, "who"), area = G(m, "area"), camera = G(m, "camera");
            if (who.StartsWith("UNKNOWN", StringComparison.OrdinalIgnoreCase))
                return Make(AlertKind.RestrictedAreaUnknown, "Unknown person in a restricted area",
                    $"A person the system could not name was seen in {area} by {camera}.", camera,
                    [Fact("Area", area), Fact("Person", "Not recognised"), Fact("Camera", camera)]);

            return Make(AlertKind.RestrictedAreaPerson, $"{who} in a restricted area",
                $"{who} was seen in {area} by {camera} and is not on the list for this area.", camera,
                [Fact("Area", area), Fact("Person", who), Fact("Camera", camera)]);
        }

        if ((m = RestrictedReview().Match(text)).Success)
        {
            string area = G(m, "area"), camera = G(m, "camera");
            return Make(AlertKind.RestrictedAreaReview, "Unverified person in a restricted area",
                $"The system could not be sure who was seen in {area} by {camera}, so it gave no name. A person must check.", camera,
                [Fact("Area", area), Fact("Person", "Identity unverified"), Fact("Camera", camera)]);
        }

        if ((m = RestrictedDegraded().Match(text)).Success)
        {
            string device = G(m, "device");
            return Make(AlertKind.RestrictedAreaDegraded, "Restricted area check failed",
                $"The restricted-area rules could not be read at {device}. Access was refused and no door was opened.", device,
                [Fact("Device", device), Fact("Door or barrier", "Not opened")]);
        }

        if ((m = AccessConfiguration().Match(text)).Success)
        {
            string device = G(m, "device");
            return Make(AlertKind.AccessConfigurationDegraded, "Door set-up problem",
                $"The face check for {device} could not be worked out. The entry was refused and no door was opened.", device,
                [Fact("Device", device), Fact("Door or barrier", "Not opened")]);
        }

        if ((m = CardFaceMismatch().Match(text)).Success)
        {
            string reader = G(m, "reader"), owner = G(m, "owner"), camera = G(m, "camera"), face = G(m, "face");
            return Make(AlertKind.CardFaceMismatch, "Card and face do not match",
                $"At {reader} the card belongs to {owner}, but camera {camera} saw {face}. Entry was refused.", reader,
                [Fact("Reader", reader), Fact("Card belongs to", owner), Fact("Face seen", face), Fact("Camera", camera)]);
        }

        if ((m = InvalidCredential().Match(text)).Success)
        {
            string card = G(m, "card"), state = G(m, "state"), person = G(m, "person"),
                reader = G(m, "reader"), direction = G(m, "direction");
            return Make(AlertKind.InvalidCredential, "Invalid card used",
                $"Card {card} ({state}), assigned to {person}, was used at {reader} ({direction}). Entry was refused.", reader,
                [Fact("Card", card), Fact("Card state", state), Fact("Assigned to", person),
                 Fact("Reader", reader), Fact("Direction", direction)]);
        }

        if ((m = BlacklistPlate().Match(text)).Success)
        {
            string camera = G(m, "camera"), plate = G(m, "plate"), listed = G(m, "listed");
            bool near = listed.Length > 0 && !string.Equals(listed, plate, StringComparison.OrdinalIgnoreCase);
            return Make(AlertKind.WatchlistPlate, $"Watchlist plate: {(near ? listed : plate)}",
                near
                    ? $"Plate {plate} was read at {camera}. It is close to watchlist plate {listed}. Check the picture before acting."
                    : $"Plate {plate} is on the watchlist and was read at {camera}. Check the picture before acting.",
                camera,
                [Fact("Plate read", plate), Fact("Watchlist plate", near ? listed : plate), Fact("Camera", camera)],
                [Fact("Read score", G(m, "score")), Fact("Edit distance", G(m, "distance")), Fact("Observed at", G(m, "at"))]);
        }

        if ((m = EnrolmentPhoto().Match(text)).Success)
        {
            string name = G(m, "name"), other = G(m, "other"), category = G(m, "category");
            bool watchlist = string.Equals(category, "Blacklist", StringComparison.OrdinalIgnoreCase);
            bool vip = string.Equals(category, "VIP", StringComparison.OrdinalIgnoreCase);
            string who = watchlist ? "who is on the watchlist" : vip ? "who is on the VIP list" : "who is already on record";
            return Make(AlertKind.EnrolmentScreening, "Enrolment photo looks like another person",
                $"A new photo of {name} looks like {other}, {who}. The photo was not enrolled.", "Enrolment",
                [Fact("New photo of", name), Fact("Looks like", other),
                 Fact("List", watchlist ? "Watchlist" : vip ? "VIP" : "On record")],
                [Fact("Photo file", G(m, "file")), Fact("Person ids", $"{G(m, "id")} and {G(m, "otherId")}"),
                 Fact("Match score", G(m, "score"))]);
        }

        if ((m = GalleryIntegrity().Match(text)).Success)
        {
            string count = G(m, "count"), a = G(m, "a"), b = G(m, "b");
            string pairs = count == "1" ? "One pair of people on record has" : $"{count} pairs of people on record have";
            return Make(AlertKind.GalleryConflict, "Two people on record look alike",
                $"{pairs} photos that look alike. The closest pair is {a} and {b}. One of them may be a duplicate.", "Enrolment",
                [Fact("Pairs", count), Fact("Closest pair", $"{a} and {b}")],
                [Fact("Person ids", $"{G(m, "aId")} and {G(m, "bId")}"), Fact("Match score", G(m, "score"))]);
        }

        if ((m = CameraOffline().Match(text)).Success)
        {
            string camera = G(m, "camera"), since = G(m, "since"), duration = G(m, "duration");
            return Make(AlertKind.CameraOffline, $"Camera offline: {camera}",
                $"{camera} has sent no picture since {since} ({duration}).", camera,
                [Fact("Device", camera), Fact("Offline since", since), Fact("Offline for", duration + " when the alert opened")]);
        }

        if ((m = CameraRestored().Match(text)).Success)
        {
            string camera = G(m, "camera"), duration = G(m, "duration");
            return Make(AlertKind.CameraRestored, $"Camera back online: {camera}",
                $"{camera} is sending pictures again, after {duration} without one.", camera,
                [Fact("Device", camera), Fact("Was offline for", duration)]);
        }

        if ((m = WorkerStopped().Match(text)).Success || (m = WorkerSilent().Match(text)).Success)
        {
            string since = G(m, "since"), duration = G(m, "duration");
            bool stopped = text.StartsWith("Vision Worker stopped", StringComparison.Ordinal);
            return Make(AlertKind.WorkerStopped, stopped ? "Vision Worker stopped" : "Vision Worker not responding",
                (stopped
                    ? $"The Vision Worker reported a stop at {since} and has not come back ({duration})."
                    : $"The Vision Worker has sent no heartbeat since {since} ({duration}).") +
                " Recognition, plate reading and camera alerts are not running.", "Vision Worker",
                [Fact("Service", "Vision Worker"), Fact("Since", since), Fact("For", duration + " when the alert opened")]);
        }

        if ((m = WorkerRestored().Match(text)).Success)
            return Make(AlertKind.WorkerRestored, "Vision Worker running again",
                $"The Vision Worker is running again. Its heartbeat came back after {G(m, "duration")}.", "Vision Worker",
                [Fact("Service", "Vision Worker"), Fact("Was down for", G(m, "duration"))]);

        if ((m = DashboardUnreachable().Match(text)).Success)
        {
            string since = G(m, "since"), duration = G(m, "duration");
            return Make(AlertKind.DashboardUnreachable, "Dashboard unreachable",
                $"The Vision Worker has had no answer from the dashboard since {since} ({duration}). Operators may be looking at a stale page.",
                "Dashboard",
                [Fact("Service", "Dashboard"), Fact("Since", since), Fact("For", duration + " when the alert opened")],
                [Fact("Address checked", G(m, "url"))]);
        }

        if ((m = DashboardRestored().Match(text)).Success)
            return Make(AlertKind.DashboardRestored, "Dashboard reachable again",
                $"The dashboard answers the Vision Worker again, after {G(m, "duration")}.", "Dashboard",
                [Fact("Service", "Dashboard"), Fact("Was unreachable for", G(m, "duration"))]);

        if ((m = RecognitionUnavailable().Match(text)).Success)
            return Make(AlertKind.RecognitionDegraded, "Face recognition not working",
                "Face recognition is not working, so no face events are being recorded.", "Vision Worker",
                [Fact("Service", "Face recognition")], [Fact("Reason", G(m, "reason"))]);

        if (text.StartsWith("Face recognition recovered", StringComparison.Ordinal) ||
            text.StartsWith("Recognition gallery recovered", StringComparison.Ordinal))
            return Make(AlertKind.RecognitionRecovered, "Face recognition working again",
                "Face recognition is working again. New sightings are confirmed from fresh pictures.", "Vision Worker",
                [Fact("Service", "Face recognition")]);

        // ---- by source, when no pattern knows the text ----------------------

        string plain = Scrub(text);

        if (string.Equals(source, "EnrollmentScreening", StringComparison.OrdinalIgnoreCase))
            return Make(AlertKind.EnrolmentScreening, "Enrolment check", Sentence(plain), "Enrolment");

        if (string.Equals(source, "Recognition health", StringComparison.OrdinalIgnoreCase))
            return Make(AlertKind.RecognitionDegraded, "Face recognition problem",
                "Face recognition reported a problem with its photo gallery. Some people may not be recognised.", "Vision Worker",
                [Fact("Service", "Face recognition")], [Fact("Reason", plain)]);

        return Make(AlertKind.Other, FallbackTitle(plain), Sentence(plain), "");
    }

    private static string G(Match match, string name) => match.Groups[name].Value.Trim();

    private static string Sentence(string plain) => plain.Length == 0 ? "The alert has no message." : plain;

    /// <summary>The first clause of an unknown message, never longer than 70 characters.</summary>
    private static string FallbackTitle(string plain)
    {
        if (plain.Length == 0) return "Security alert";

        int cut = plain.IndexOfAny([':', '.']);
        string head = cut > 0 && cut <= 70 ? plain[..cut] : plain.Length <= 70 ? plain : "Security alert";
        head = head.Trim();
        if (head.Length == 0) return "Security alert";

        // "RESTRICTED AREA ..." style headings are written in capitals: calm them down.
        if (!head.Any(char.IsLower))
            head = char.ToUpperInvariant(head[0]) + head[1..].ToLowerInvariant();
        return head;
    }

    // The marker carries the camera's full name, which can hold its own "[Group: ...]".
    [GeneratedRegex(@"\s*\[health:(?:[^\[\]]|\[[^\[\]]*\])*\]\s*$", Options)]
    private static partial Regex HealthMarker();

    // " [Group: Hostels | Bldg: Gate]" after a camera name: a bracket whose content has "Word:".
    [GeneratedRegex(@"\s\[(?!health:)[^\[\]]*?[A-Za-z][A-Za-z ]*:[^\[\]]*\]", Options)]
    private static partial Regex CameraMetadata();

    [GeneratedRegex(@"\s*\(PersonId \d+,\s*(?<category>[^)]+)\)", Options)]
    private static partial Regex PersonIdWithCategory();

    [GeneratedRegex(@"\s*\(PersonId \d+\)", Options)]
    private static partial Regex PersonIdAlone();

    [GeneratedRegex(@"\s*\(edit distance \d+\)", Options)]
    private static partial Regex EditDistance();

    [GeneratedRegex(@",?\s*score \d+[.,]\d+", Options)]
    private static partial Regex ScoreWord();

    [GeneratedRegex(@"\s+at \d[.,]\d+(?=[\s.,;)]|$)", Options)]
    private static partial Regex AtScore();

    [GeneratedRegex(@",?\s*observed at \d{4}-\d{2}-\d{2}T[^\s,;]*?(?=\.?(\s|$))", Options)]
    private static partial Regex ObservedAt();

    [GeneratedRegex(@"\s{2,}", Options)]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^Blacklist face detected: (?<name>.+) at (?<camera>.+?)\.$", Options)]
    private static partial Regex BlacklistFace();

    [GeneratedRegex(@"^VIP face detected: (?<name>.+) at (?<camera>.+?)\.$", Options)]
    private static partial Regex VipFace();

    [GeneratedRegex(@"^RESTRICTED AREA VIOLATION: (?<who>.+) detected in '(?<area>.+)' by (?<camera>.+?)\. Not on the authorization list", Options)]
    private static partial Regex RestrictedViolation();

    [GeneratedRegex(@"^RESTRICTED AREA REVIEW: Identity unverified .*? in '(?<area>.+)' by (?<camera>.+?)\. Authorization cannot", Options)]
    private static partial Regex RestrictedReview();

    [GeneratedRegex(@"^RESTRICTED AREA ENFORCEMENT DEGRADED at (?<device>.+?): policy/database lookup failed", Options)]
    private static partial Regex RestrictedDegraded();

    [GeneratedRegex(@"^ACCESS CONFIGURATION DEGRADED at (?<device>.+?): face-verification mapping", Options)]
    private static partial Regex AccessConfiguration();

    [GeneratedRegex(@"^CARD/FACE MISMATCH at (?<reader>.+?): credential belongs to (?<owner>.+) but mapped camera (?<camera>.+) observed (?<face>.+)\. Transaction denied\.$", Options)]
    private static partial Regex CardFaceMismatch();

    [GeneratedRegex(@"^INVALID CREDENTIAL USED: '(?<card>.*?)' \((?<state>[^)]*)\) assigned to (?<person>.+) presented at (?<reader>.+) \((?<direction>[^)]*)\)\. Transaction rejected\.$", Options)]
    private static partial Regex InvalidCredential();

    [GeneratedRegex(@"^Blacklist plate hit at camera '(?<camera>.+?)': read '(?<plate>[^']*)'(?: fuzzy-matched to watchlist '(?<listed>[^']*)' \(edit distance (?<distance>\d+)\))?, score (?<score>\d+[.,]\d+), observed at (?<at>\S+?)\. Verify evidence before acting\.$", Options)]
    private static partial Regex BlacklistPlate();

    [GeneratedRegex(@"^Enrollment photo '(?<file>.+?)' of '(?<name>.+?)' \(PersonId (?<id>\d+)\) matches '(?<other>.+?)' \(PersonId (?<otherId>\d+), (?<category>[^)]+)\) at (?<score>\d+[.,]\d+)\. The photo was NOT enrolled\.$", Options)]
    private static partial Regex EnrolmentPhoto();

    [GeneratedRegex(@"^Gallery integrity: (?<count>\d+) cross-person face conflict\(s\)\. Worst: '(?<a>.+?)' \(PersonId (?<aId>\d+)\) vs '(?<b>.+?)' \(PersonId (?<bId>\d+)\) at (?<score>\d+[.,]\d+)\.", Options)]
    private static partial Regex GalleryIntegrity();

    [GeneratedRegex(@"^Camera '(?<camera>.+?)' offline: no frame since (?<since>[^()]+?) \((?<duration>[^)]+)\)", Options)]
    private static partial Regex CameraOffline();

    [GeneratedRegex(@"^Camera '(?<camera>.+?)' restored: frames again after (?<duration>.+?) without a frame\.$", Options)]
    private static partial Regex CameraRestored();

    [GeneratedRegex(@"^Vision Worker stopped: it reported a stop at (?<since>[^()]+?) and has not come back \((?<duration>[^)]+)\)", Options)]
    private static partial Regex WorkerStopped();

    [GeneratedRegex(@"^Vision Worker not responding: no heartbeat since (?<since>[^()]+?) \((?<duration>[^)]+)\)", Options)]
    private static partial Regex WorkerSilent();

    [GeneratedRegex(@"^Vision Worker running again: heartbeat back after (?<duration>.+?)\.$", Options)]
    private static partial Regex WorkerRestored();

    [GeneratedRegex(@"^Dashboard unreachable: no live hub connection and no answer from (?<url>\S+) since (?<since>[^()]+?) \((?<duration>[^)]+)\)", Options)]
    private static partial Regex DashboardUnreachable();

    [GeneratedRegex(@"^Dashboard reachable again after (?<duration>.+?)\.$", Options)]
    private static partial Regex DashboardRestored();

    [GeneratedRegex(@"^Face recognition unavailable; face events suppressed\. Reason: (?<reason>.+)$", Options)]
    private static partial Regex RecognitionUnavailable();
}
