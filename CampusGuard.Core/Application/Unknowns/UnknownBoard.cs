using System.Globalization;
using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Unknowns.Queries;

namespace CampusGuard.Core.Application.Unknowns;

/// <summary>How the Unknown faces list is ordered.</summary>
public enum UnknownOrder
{
    Newest,

    /// <summary>Offered only while some record was seen more than once (decision d).</summary>
    SeenMostOften
}

/// <summary>What the Unknown faces page shows: one status, one camera (or all), a search, an order.</summary>
public sealed record UnknownFilter(string Status, string Camera, string Search, UnknownOrder Order)
{
    /// <summary>The page opens on the faces that still need a decision.</summary>
    public static readonly UnknownFilter Default = new(UnknownLifecycle.New, "", "", UnknownOrder.Newest);

    public bool IsDefault => this == Default;
}

/// <summary>What an operator can do with one unknown face.</summary>
public enum UnknownActionKind
{
    EnrolNew,
    LinkToPerson,
    Flag,
    Unflag,
    Dismiss,
    Reopen,
    CreateIncident,
    OpenPerson
}

/// <summary>One action of the chosen face, with the line that says what it does.</summary>
public sealed record UnknownAction(UnknownActionKind Kind, string Label, string Help, bool IsMain = false);

/// <summary>How a decision is taken back.</summary>
public enum UnknownUndoKind
{
    /// <summary>Dismissed, was to review: reopen.</summary>
    Reopen,

    /// <summary>Dismissed, was flagged: reopen, then flag again with the note it had.</summary>
    ReopenThenFlag,

    /// <summary>Flagged, was to review: remove the flag.</summary>
    Unflag,

    /// <summary>Flag removed: flag again with the note it had.</summary>
    Flag,

    /// <summary>Reopened: dismiss again with the note it had.</summary>
    Dismiss
}

/// <summary>One record of an Undo, with the note the record had before the decision.</summary>
public sealed record UnknownUndoStep(int Id, UnknownUndoKind Kind, string Note);

/// <summary>
/// The rules of the Unknown faces page, kept pure so the tests can read them:
/// counts, filter, order, the words for a record, what can be done with it, and
/// how a decision is taken back. One record is one camera sighting; the count and
/// the time range are shown only when the data has them (decision d).
/// </summary>
public static class UnknownBoard
{
    /// <summary>The four lists of the page, in the order of its chips.</summary>
    public static readonly IReadOnlyList<string> Statuses =
        [UnknownLifecycle.New, UnknownLifecycle.Flagged, UnknownLifecycle.Enrolled, UnknownLifecycle.Dismissed];

    public const string EnrolNewLabel = "Enrol as a new person";
    public const string LinkLabel = "Same as someone on record";
    public const string FlagLabel = "Flag for security";
    public const string UnflagLabel = "Remove flag";
    public const string DismissLabel = "Dismiss";
    public const string ReopenLabel = "Reopen";
    public const string CreateIncidentLabel = "Create incident";
    public const string OpenPersonLabel = "Open person";

    /// <summary>Decision j: the incident is opened for the camera; the record itself is not linked yet.</summary>
    public const string CreateIncidentHelp = "Opens a new case for this camera.";

    public static string StatusLabel(string? status) => status switch
    {
        UnknownLifecycle.New => "To review",
        UnknownLifecycle.Flagged => "Flagged",
        UnknownLifecycle.Enrolled => "Enrolled",
        UnknownLifecycle.Dismissed => "Dismissed",
        _ => string.IsNullOrWhiteSpace(status) ? "To review" : status.Trim()
    };

    public static int Count(IEnumerable<UnknownReviewDto> records, string status) =>
        records.Count(record => record.Status == status);

    /// <summary>
    /// True when some record was seen more than once. Today every record is one
    /// sighting, so the count, the time range and "Seen most often" stay hidden.
    /// </summary>
    public static bool HasRepeatSightings(IEnumerable<UnknownReviewDto> records) =>
        records.Any(record => record.SeenCount > 1);

    /// <summary>The cameras the loaded records come from, by display name.</summary>
    public static IReadOnlyList<string> Cameras(IEnumerable<UnknownReviewDto> records) =>
        records.Select(record => record.CameraId ?? "")
            .Where(camera => camera.Trim().Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(camera => ActivityDevices.DisplayName(camera), StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static DateTime LastSeen(UnknownReviewDto record) =>
        record.LastSeenLocal is { } last && last > record.FirstSeenLocal ? last : record.FirstSeenLocal;

    /// <summary>The records of one list, filtered and ordered.</summary>
    public static List<UnknownReviewDto> Apply(IEnumerable<UnknownReviewDto> records, UnknownFilter filter)
    {
        var all = records as IReadOnlyCollection<UnknownReviewDto> ?? records.ToList();
        string search = (filter.Search ?? "").Trim();

        var matches = all
            .Where(record => record.Status == filter.Status)
            .Where(record => string.IsNullOrEmpty(filter.Camera) ||
                             string.Equals(record.CameraId, filter.Camera, StringComparison.OrdinalIgnoreCase))
            .Where(record => search.Length == 0 || Matches(record, search));

        // "Seen most often" means something only while some record has a count above 1.
        return filter.Order == UnknownOrder.SeenMostOften && HasRepeatSightings(all)
            ? matches.OrderByDescending(record => record.SeenCount).ThenByDescending(LastSeen).ThenByDescending(record => record.Id).ToList()
            : matches.OrderByDescending(LastSeen).ThenByDescending(record => record.Id).ToList();
    }

    /// <summary>The search reads the record number, the camera, the status, the reviewer and the enrolled person.</summary>
    public static bool Matches(UnknownReviewDto record, string search)
    {
        bool Has(string? text) => !string.IsNullOrEmpty(text) && text.Contains(search, StringComparison.OrdinalIgnoreCase);

        return Has(record.Id.ToString(CultureInfo.InvariantCulture)) ||
               Has(record.CameraId) ||
               Has(record.Status) ||
               Has(StatusLabel(record.Status)) ||
               Has(record.ReviewedBy) ||
               Has(record.EnrolledPersonName);
    }

    /// <summary>"Seen once", "Seen 4 times".</summary>
    public static string SeenLine(UnknownReviewDto record) =>
        record.SeenCount > 1 ? $"Seen {record.SeenCount} times" : "Seen once";

    /// <summary>"Today 14:05", "Yesterday 09:30", "07 Dec 2026 18:02".</summary>
    public static string DayTime(DateTime local, DateTime nowLocal)
    {
        string time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (local.Date == nowLocal.Date) return "Today " + time;
        if (local.Date == nowLocal.Date.AddDays(-1)) return "Yesterday " + time;
        return local.ToString("dd MMM yyyy HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>One time for one sighting; a range ("Today 14:05 to 14:20") when the record has more.</summary>
    public static string WhenLine(UnknownReviewDto record, DateTime nowLocal)
    {
        DateTime last = LastSeen(record);
        if (record.SeenCount <= 1 || last <= record.FirstSeenLocal)
            return DayTime(record.FirstSeenLocal, nowLocal);

        return last.Date == record.FirstSeenLocal.Date
            ? DayTime(record.FirstSeenLocal, nowLocal) + " to " + last.ToString("HH:mm", CultureInfo.InvariantCulture)
            : DayTime(record.FirstSeenLocal, nowLocal) + " to " + DayTime(last, nowLocal);
    }

    /// <summary>
    /// What was decided, by whom and when; null for a face nobody decided on. A
    /// reopened record keeps its reviewer in the database, but it is "to review"
    /// again, so nothing is claimed for it.
    /// </summary>
    public static string? DecisionLine(UnknownReviewDto record, DateTime nowLocal)
    {
        if (record.Status is not (UnknownLifecycle.Flagged or UnknownLifecycle.Dismissed or UnknownLifecycle.Enrolled))
            return null;

        string by = string.IsNullOrWhiteSpace(record.ReviewedBy) ? "" : " by " + record.ReviewedBy.Trim();
        string at = record.ReviewedLocal is { } when ? ", " + DayTime(when, nowLocal) : "";
        string note = string.IsNullOrWhiteSpace(record.Note) ? "" : " Note: " + record.Note.Trim();

        if (record.Status == UnknownLifecycle.Enrolled)
        {
            string person = string.IsNullOrWhiteSpace(record.EnrolledPersonName) ? "a person on record" : record.EnrolledPersonName.Trim();
            return $"Enrolled as {person}{by}{at}.";
        }

        return $"{StatusLabel(record.Status)}{by}{at}.{note}";
    }

    /// <summary>
    /// What can be done with a record, in the order the page shows it. Nothing for an
    /// account that may not decide (a Viewer). Every function of the old page is kept
    /// (decision e): a flagged or dismissed face can still be enrolled.
    /// </summary>
    public static IReadOnlyList<UnknownAction> Actions(UnknownReviewDto record, bool canDecide, bool hasSnapshot)
    {
        var actions = new List<UnknownAction>();
        if (!canDecide)
            return actions;

        void Enrol(bool main)
        {
            // Enrolment starts from the snapshot; without one there is nothing to enrol from.
            if (hasSnapshot)
                actions.Add(new(UnknownActionKind.EnrolNew, EnrolNewLabel,
                    "Student or staff not yet in the system. Opens enrolment with this snapshot.", main));
            actions.Add(new(UnknownActionKind.LinkToPerson, LinkLabel, "Pick the person. Their photos are not changed."));
        }

        switch (record.Status)
        {
            case UnknownLifecycle.New:
                Enrol(main: true);
                actions.Add(new(UnknownActionKind.Flag, FlagLabel, "Looks suspicious. Keeps it on the list for every operator."));
                actions.Add(new(UnknownActionKind.Dismiss, DismissLabel, "A passer-by, or the picture is not useful."));
                break;

            case UnknownLifecycle.Flagged:
                actions.Add(new(UnknownActionKind.CreateIncident, CreateIncidentLabel, CreateIncidentHelp, IsMain: true));
                actions.Add(new(UnknownActionKind.Unflag, UnflagLabel, "Back to the review list."));
                actions.Add(new(UnknownActionKind.Dismiss, DismissLabel, "Checked and not a concern."));
                Enrol(main: false);
                break;

            case UnknownLifecycle.Dismissed:
                actions.Add(new(UnknownActionKind.Reopen, ReopenLabel, "Put it back on the review list.", IsMain: true));
                Enrol(main: false);
                break;

            case UnknownLifecycle.Enrolled:
                if (record.EnrolledPersonId.HasValue)
                    actions.Add(new(UnknownActionKind.OpenPerson, OpenPersonLabel, "The person this face was enrolled as.", IsMain: true));
                break;
        }

        return actions;
    }

    /// <summary>The ticked records that can be dismissed together: to review or flagged.</summary>
    public static List<UnknownReviewDto> Dismissable(IEnumerable<UnknownReviewDto> records, IReadOnlySet<int> ticked) =>
        records.Where(record => ticked.Contains(record.Id) && UnknownLifecycle.CanDismiss(record.Status)).ToList();

    /// <summary>
    /// How a decision on <paramref name="before"/> (the record as it was) is taken
    /// back; null when it cannot be (a face marked as enrolled stays enrolled).
    /// The earlier reviewer and time are not restored: the Undo is a decision of its
    /// own, and the audit log keeps both.
    /// </summary>
    public static UnknownUndoStep? UndoOf(UnknownActionKind done, UnknownReviewDto before)
    {
        string note = before.Note ?? "";
        return (done, before.Status) switch
        {
            (UnknownActionKind.Dismiss, UnknownLifecycle.New) => new(before.Id, UnknownUndoKind.Reopen, note),
            (UnknownActionKind.Dismiss, UnknownLifecycle.Flagged) => new(before.Id, UnknownUndoKind.ReopenThenFlag, note),
            (UnknownActionKind.Flag, UnknownLifecycle.New) => new(before.Id, UnknownUndoKind.Unflag, note),
            (UnknownActionKind.Unflag, UnknownLifecycle.Flagged) => new(before.Id, UnknownUndoKind.Flag, note),
            (UnknownActionKind.Reopen, UnknownLifecycle.Dismissed) => new(before.Id, UnknownUndoKind.Dismiss, note),
            _ => null
        };
    }

    /// <summary>"Dismissed the face from Main Gate.", "Dismissed 3 faces."</summary>
    public static string DoneLine(UnknownActionKind done, IReadOnlyList<UnknownReviewDto> records)
    {
        if (records.Count == 0)
            return "Nothing was changed.";

        string what = records.Count == 1
            ? "the face from " + ActivityDevices.DisplayName(records[0].CameraId)
            : records.Count.ToString(CultureInfo.InvariantCulture) + " faces";

        return done switch
        {
            UnknownActionKind.Dismiss => $"Dismissed {what}.",
            UnknownActionKind.Flag => $"Flagged {what}.",
            UnknownActionKind.Unflag => records.Count == 1 ? "Flag removed." : $"Flag removed from {what}.",
            UnknownActionKind.Reopen => records.Count == 1 ? "Reopened. It is back on the review list." : $"Reopened {what}.",
            UnknownActionKind.LinkToPerson => $"Marked {what} as enrolled.",
            _ => "Saved."
        };
    }
}
