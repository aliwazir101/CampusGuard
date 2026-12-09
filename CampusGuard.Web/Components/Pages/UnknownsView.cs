using System.Globalization;
using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Unknowns;
using CampusGuard.Core.Application.Unknowns.Queries;
using CampusGuard.Web.Components.UI;

namespace CampusGuard.Web.Components.Pages;

/// <summary>
/// The words, colours, links and role rules of the Unknown faces page (UI-3),
/// kept outside the page so the tests can read them. The data rules (counts,
/// filter, order, actions, Undo) are in <see cref="UnknownBoard"/>.
/// </summary>
public static class UnknownsView
{
    public const string Title = "Unknown faces";
    public const string Purpose = "People the cameras saw but could not name. Decide what each one is, so the list stays short.";

    public const string Hint =
        "Tick several passers-by and dismiss them together. Snapshots are removed by the retention rule; your decision stays on record.";

    /// <summary>A Viewer opens the page and reads; the server refuses every decision anyway.</summary>
    public const string ReadOnlyLine = "You can look at these faces. Only an operator or an administrator can decide on them.";

    public const string LoadingLine = "Loading the unknown faces...";
    public const string LoadFailedLine = "The unknown faces could not be loaded. What is shown may be old. The page tries again by itself.";

    public const string ChooseTitle = "No face chosen.";
    public const string ChooseLine = "Choose a face on the left to see it here.";

    public const string NoSnapshot = "No snapshot";
    public const string SnapshotRemoved = "Removed";
    public const string SnapshotExpiredLine = "The snapshot was removed after its keeping time. The record and the decision stay.";
    public const string NoSnapshotLine = "No snapshot was saved for this record.";

    public const string NoteLabel = "Note (optional, saved with your decision)";
    public const string PickerHeading = "Who is it?";
    public const string PickerHint = "Type at least two letters of a name or a registration number.";

    /// <summary>What marking a face as someone on record does, said before it is saved.</summary>
    public const string PickerEffect = "The record is marked as enrolled and linked to this person. The person's photos are not changed.";

    /// <summary>The second view: snapshot files on disk that no record points to. Administrators only.</summary>
    public const string FilesViewName = "files";
    public const string FilesHref = "/unknowns?view=files";
    public const string FilesTitle = "Snapshot files with no record";
    public const string FilesPurpose =
        "Unknown-face snapshots on disk that no review record points to. They are older than the review list, or their record is gone.";
    public const string FilesAdminOnlyLine = "Only an administrator can open the snapshot files with no record.";

    public const int PageStep = 24;

    /// <summary>How long the Undo button stays after a decision.</summary>
    public const int UndoSeconds = 10;

    public const string AllCameras = "";
    public const string NewestValue = "newest";
    public const string OftenValue = "often";

    // ---- colours -------------------------------------------------------

    /// <summary>To review asks for a decision, flagged is a concern, enrolled is done, dismissed is quiet.</summary>
    public static Tone ToneOf(string? status) => status switch
    {
        UnknownLifecycle.Flagged => Tone.Danger,
        UnknownLifecycle.Enrolled => Tone.Success,
        UnknownLifecycle.Dismissed => Tone.Neutral,
        _ => Tone.Warning
    };

    // ---- chips ---------------------------------------------------------

    /// <summary>Four lists, each with its count (the old page's fifth tile, Total, is their sum).</summary>
    public static IReadOnlyList<ChipOption> StatusChips(IReadOnlyCollection<UnknownReviewDto> records) =>
        UnknownBoard.Statuses
            .Select(status => new ChipOption(status, UnknownBoard.StatusLabel(status), UnknownBoard.Count(records, status)))
            .ToList();

    public static string StatusOf(string? chip) =>
        UnknownBoard.Statuses.Contains(chip ?? "") ? chip! : UnknownLifecycle.New;

    public static readonly IReadOnlyList<ChipOption> OrderChips =
    [
        new(NewestValue, "Newest first"),
        new(OftenValue, "Seen most often")
    ];

    public static UnknownOrder OrderOf(string? chip) => chip == OftenValue ? UnknownOrder.SeenMostOften : UnknownOrder.Newest;

    public static string ChipOf(UnknownOrder order) => order == UnknownOrder.SeenMostOften ? OftenValue : NewestValue;

    // ---- empty lists ---------------------------------------------------

    public static string EmptyTitle(string status, bool filtered) =>
        filtered ? "No face matches this search." : status switch
        {
            UnknownLifecycle.Flagged => "No flagged faces.",
            UnknownLifecycle.Enrolled => "Nobody was enrolled from this list.",
            UnknownLifecycle.Dismissed => "Nothing was dismissed.",
            _ => "No unknown faces waiting."
        };

    public static string? EmptyLine(string status, bool filtered) =>
        filtered ? "Choose \"Reset\" to see the whole list again." : status switch
        {
            UnknownLifecycle.New => "New ones appear here as cameras see them.",
            UnknownLifecycle.Flagged => "A face you flag stays here for every operator until someone decides on it.",
            _ => null
        };

    // ---- roles ---------------------------------------------------------

    /// <summary>Flag, dismiss, reopen, enrol: Admin and Operator. A Viewer reads.</summary>
    public static bool CanDecide(string? role) => AccessControl.CanManage(role);

    /// <summary>The People page refuses a Viewer, so the link is not offered to one.</summary>
    public static bool CanCompare(string? role) => AccessControl.CanManage(role);

    public static bool CanSeeFiles(string? role) => AccessControl.IsAdmin(role);

    // ---- one record ----------------------------------------------------

    public static string Camera(UnknownReviewDto record) =>
        string.IsNullOrWhiteSpace(record.CameraId) ? "Camera not recorded" : ActivityDevices.DisplayName(record.CameraId);

    public static string? SnapshotUrl(string? fileName) =>
        string.IsNullOrWhiteSpace(fileName) ? null : "/snapshots/" + Uri.EscapeDataString(fileName);

    /// <summary>The whole camera frame saved with the face crop, when the file name has one.</summary>
    public static string? FullFrameUrl(UnknownReviewDto record) =>
        SnapshotUrl(UnknownEvidenceFiles.GetFullFrameFileName(record.SnapshotFile));

    public const string NoName = "Unknown person";

    /// <summary>The chosen face's heading: the person it was enrolled as, once it has one.</summary>
    public static string Heading(UnknownReviewDto record) =>
        record.Status == UnknownLifecycle.Enrolled && !string.IsNullOrWhiteSpace(record.EnrolledPersonName)
            ? record.EnrolledPersonName.Trim()
            : NoName;

    /// <summary>The word in the picture box when there is no picture to ask for.</summary>
    public static string PictureWord(UnknownReviewDto record) => record.SnapshotExpired ? SnapshotRemoved : NoSnapshot;

    /// <summary>What a screen reader hears for a tile.</summary>
    public static string OpenLabel(UnknownReviewDto record, DateTime nowLocal, bool showSeen) =>
        $"Unknown face, {UnknownBoard.StatusLabel(record.Status)}, {Camera(record)}, {UnknownBoard.WhenLine(record, nowLocal)}" +
        (showSeen ? ", " + UnknownBoard.SeenLine(record) : "");

    public static string TickLabel(UnknownReviewDto record, DateTime nowLocal) =>
        $"Select the face from {Camera(record)}, {UnknownBoard.WhenLine(record, nowLocal)}";

    /// <summary>The facts of the chosen face. The count and the last time appear only when the data has them (decision d).</summary>
    public static IReadOnlyList<(string Label, string Value)> Facts(UnknownReviewDto record, DateTime nowLocal, bool showSeen)
    {
        var facts = new List<(string, string)>
        {
            ("Camera", Camera(record)),
            (showSeen ? "First seen" : "Seen", UnknownBoard.DayTime(record.FirstSeenLocal, nowLocal))
        };

        if (showSeen)
        {
            facts.Add(("Last seen", UnknownBoard.DayTime(UnknownBoard.LastSeen(record), nowLocal)));
            facts.Add(("Seen", record.SeenCount > 1 ? record.SeenCount.ToString(CultureInfo.InvariantCulture) + " times" : "Once"));
        }

        facts.Add(("Record", "No. " + record.Id.ToString(CultureInfo.InvariantCulture)));
        return facts;
    }

    // ---- links ---------------------------------------------------------

    /// <summary>Enrolment on the People page, started from this snapshot; saving it there marks the record as enrolled.</summary>
    public static string EnrolHref(UnknownReviewDto record) =>
        $"/persons?tab=gallery&enroll={Uri.EscapeDataString(record.SnapshotFile)}&unknownId={record.Id.ToString(CultureInfo.InvariantCulture)}";

    public static string EnrolFileHref(string fileName) => "/persons?tab=gallery&enroll=" + Uri.EscapeDataString(fileName);

    public static string CompareHref(string fileName) => "/persons?tab=compare&prefill=" + Uri.EscapeDataString(fileName);

    /// <summary>Decision j: a new case for the camera. Linking the record itself is a later batch.</summary>
    public static string IncidentHref(UnknownReviewDto record) => "/incidents?cameraId=" + Uri.EscapeDataString(record.CameraId ?? "");

    public static string PersonHref(UnknownReviewDto record) =>
        string.IsNullOrWhiteSpace(record.EnrolledPersonName) ? "/persons" : "/persons?q=" + Uri.EscapeDataString(record.EnrolledPersonName.Trim());

    /// <summary>The address an action goes to, or null when the action is a command sent from the page.</summary>
    public static string? HrefOf(UnknownAction action, UnknownReviewDto record) => action.Kind switch
    {
        UnknownActionKind.EnrolNew => EnrolHref(record),
        UnknownActionKind.CreateIncident => IncidentHref(record),
        UnknownActionKind.OpenPerson => PersonHref(record),
        _ => null
    };

    /// <summary>Quiet links under the actions: compare the face (not for a Viewer) and the camera's matches.</summary>
    public static IReadOnlyList<ActivityLink> Links(UnknownReviewDto record, string? role, bool hasSnapshot)
    {
        var links = new List<ActivityLink>();
        if (hasSnapshot && CanCompare(role))
            links.Add(new("Compare face", CompareHref(record.SnapshotFile)));
        links.Add(new("Camera matches", "/camera-matches"));
        return links;
    }

    // ---- the second view -----------------------------------------------

    public static string FilesButtonLabel(int count) =>
        count > 0 ? $"{FilesTitle} ({count.ToString(CultureInfo.InvariantCulture)})" : FilesTitle;

    /// <summary>The files no record points to, newest first, filtered by name or time.</summary>
    public static List<Services.SnapshotFile> NoRecordFiles(
        IEnumerable<Services.SnapshotFile> files, IEnumerable<UnknownReviewDto> records, string? search)
    {
        var known = records.Select(record => record.SnapshotFile)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        string find = (search ?? "").Trim();

        return files
            .Where(file => !known.Contains(file.FileName))
            // A whole frame belongs to its face crop: with a record for the crop it is that
            // record's picture ("Whole frame" on the card). Without one, nothing else on the
            // page leads to it, so it is listed here (UI-4, owner's answer i).
            .Where(file => UnknownEvidenceFiles.GetFaceCropFileName(file.FileName) is not { } crop || !known.Contains(crop))
            .Where(file => find.Length == 0 ||
                           file.FileName.Contains(find, StringComparison.OrdinalIgnoreCase) ||
                           FileTime(file.LocalTime).Contains(find, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(file => file.LocalTime)
            .ToList();
    }

    public const string WholeFrameMark = "Whole frame";

    /// <summary>A whole-frame file (<c>unknown_full_...</c>), marked so in the list of files.</summary>
    public static bool IsWholeFrame(string fileName) => UnknownEvidenceFiles.GetFaceCropFileName(fileName) != null;

    public static string FileTime(DateTime local) => local.ToString("dd MMM yyyy HH:mm:ss", CultureInfo.InvariantCulture);
}
