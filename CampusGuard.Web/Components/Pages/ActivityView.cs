using System.Globalization;
using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Activity.Queries;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Web.Components.UI;
using CampusGuard.Web.Navigation;

namespace CampusGuard.Web.Components.Pages;

/// <summary>A link under a record. Actions on the All activity page are links, never commands.</summary>
public sealed record ActivityLink(string Label, string Href);

/// <summary>A line in a record's alert box, with its meaning colour.</summary>
public sealed record ActivityNotice(Tone Tone, string Text);

/// <summary>
/// UI-2: the words and the small pure rules of the All activity page
/// (<c>/activity</c>), kept out of the markup so the tests can read them:
/// which colour an outcome gets, which links a role is offered, what a
/// record's alert box says, and the page's fixed texts.
/// </summary>
public static class ActivityView
{
    public const string Title = "All activity";
    public const string Purpose = "Every device on one page. Newest record on top.";

    /// <summary>P4: the one table of every kind of record (the menu's tab name).</summary>
    public const string TableLabel = "Latest records";
    public const string EmptyTitle = "No records yet.";
    public const string EmptyLine = "They appear here as soon as a camera sees someone or reads a number plate.";

    /// <summary>
    /// P4 (owner's note): in place of an empty box of entry and exit records,
    /// while the site has no door terminal, barrier or card reader.
    /// </summary>
    public const string NoAccessDevicesLine =
        "Entry and exit records appear here when a door terminal, barrier or card reader is connected.";

    /// <summary>The one visible action of a row: the record's details.</summary>
    public const string OpenWord = "Open";

    /// <summary>Shown when a device chip is chosen and that kind has nothing in the panel.</summary>
    public const string FilteredEmptyTitle = "Nothing from this kind of device.";
    public const string FilteredEmptyLine = "Choose \"All\" to see every device again.";

    /// <summary>UI-3: a scoped account, for a kind that exists but only outside its control room.</summary>
    public const string OutsideAreaNote = "none in your area";
    public const string NoSnapshot = "No snapshot";

    /// <summary>The end of a watchlist notice, for an account that may open the Alerts page.</summary>
    public const string WatchlistCheckAlert = "Check the alert now.";

    /// <summary>UI-3: the same, for an account that may not (a Viewer).</summary>
    public const string WatchlistTellSupervisor = "Tell your supervisor now.";

    public const string ScoreLine =
        "How close the face was to the enrolled photos, from 0 to 1. " +
        "The outcome above is what the system decided; the score alone decides nothing.";

    // ---- device chips --------------------------------------------------

    public const string AllDevices = "all";

    /// <summary>The chips above the table, in order. A barrier or other access device has no chip of its own.</summary>
    public static readonly IReadOnlyList<(string Value, string Label, ActivityDeviceKind Kind)> DeviceChips =
    [
        ("camera", "Cameras", ActivityDeviceKind.Camera),
        ("faceterminal", "Face terminals", ActivityDeviceKind.FaceTerminal),
        ("anpr", "Plate cameras", ActivityDeviceKind.Anpr),
        ("cardreader", "Card readers", ActivityDeviceKind.CardReader)
    ];

    /// <summary>The device kind of a chip value; null for "all" and for anything unknown.</summary>
    public static ActivityDeviceKind? DeviceOf(string? chip)
    {
        foreach (var (value, _, kind) in DeviceChips)
            if (string.Equals(value, chip, StringComparison.Ordinal))
                return kind;
        return null;
    }

    /// <summary>
    /// The chips with today's counts, only for kinds the site has (P4, owner's
    /// note): Cameras always; a face terminal, plate camera or card reader
    /// when one is connected or sent a record today. A kind that exists only
    /// outside a scoped account's control room stays as a disabled chip that
    /// says "none in your area"; a kind the site does not have gets no chip.
    /// </summary>
    public static IReadOnlyList<ChipOption> Chips(ActivityFeedDto feed)
    {
        var chips = new List<ChipOption> { new(AllDevices, "All", feed.TodayTotal) };
        foreach (var (value, label, kind) in DeviceChips)
        {
            int today = feed.TodayByDevice.GetValueOrDefault(kind);
            if (kind == ActivityDeviceKind.Camera || feed.ConnectedDevices.Contains(kind))
                chips.Add(new ChipOption(value, label, today));
            else if (feed.OutsideScopeDevices?.Contains(kind) == true)
                chips.Add(new ChipOption(value, label, today, Disabled: true, DisabledNote: OutsideAreaNote));
        }
        return chips;
    }

    /// <summary>A chip value the page can use: the stored one when it is a shown, enabled chip, else "all".</summary>
    public static string UsableChip(string? chip, ActivityFeedDto feed) =>
        DeviceOf(chip).HasValue && Chips(feed).Any(option => option.Value == chip && !option.Disabled) ? chip! : AllDevices;

    /// <summary>The kinds of device that make entry and exit records.</summary>
    public static readonly IReadOnlySet<ActivityDeviceKind> AccessKinds = new HashSet<ActivityDeviceKind>
    {
        ActivityDeviceKind.FaceTerminal, ActivityDeviceKind.CardReader, ActivityDeviceKind.AccessDevice
    };

    /// <summary>
    /// True while the site has no door terminal, barrier or card reader and no
    /// entry or exit record: the page shows <see cref="NoAccessDevicesLine"/>.
    /// A kind outside a scoped account's area counts as there.
    /// </summary>
    public static bool HasNoAccessDevices(ActivityFeedDto feed) =>
        feed.Access.Count == 0 && feed.AccessToday == 0 &&
        !feed.ConnectedDevices.Overlaps(AccessKinds) &&
        feed.OutsideScopeDevices?.Overlaps(AccessKinds) != true;

    // ---- the table -----------------------------------------------------

    /// <summary>The table's columns (the words of the Overview's Recent activity table).</summary>
    public static readonly IReadOnlyList<DataColumn> Columns =
    [
        new("time", "Time", "104px"),
        new("who", "Name or plate"),
        new("device", "Device", "26%"),
        new("outcome", "Outcome", "230px"),
        new("actions", "Actions", "104px", Hidden: true)
    ];

    /// <summary>A watchlist face or plate (WATCH-1: <see cref="Meanings"/>): the row is tinted light red with a solid red bar.</summary>
    public static bool IsFlagged(ActivityRecordDto record) => Meanings.Of(record) == Meaning.Watchlist;

    /// <summary>The letters of a row's small picture: initials for a person, none for a plate (its text is beside it).</summary>
    public static string ThumbLetters(ActivityRecordDto record) => record.IsFaceRecord ? Initials(record) : "";

    /// <summary>What the "..." button of a row is read out as.</summary>
    public static string MoreLabel(ActivityRecordDto record) => $"More actions for {record.DisplayName}";

    // ---- colour and icon -----------------------------------------------

    /// <summary>
    /// One colour, one meaning (WATCH-1, <see cref="Meanings"/>): red
    /// watchlist, green recognised, grey unknown person, amber needs review or
    /// identity unverified; then red denied, indigo plate read, green entry
    /// granted, sky blue exit, slate for anything else.
    /// </summary>
    public static Tone ToneOf(ActivityOutcome outcome) => Meanings.ToneOf(Meanings.Of(outcome), OtherTone(outcome));

    /// <summary>WATCH-1: a record's tone, with its category (a recognised VIP is purple).</summary>
    public static Tone ToneOf(ActivityRecordDto record) => Meanings.ToneOf(Meanings.Of(record), OtherTone(record.Outcome));

    private static Tone OtherTone(ActivityOutcome outcome) => outcome switch
    {
        ActivityOutcome.Denied => Tone.Danger,
        ActivityOutcome.PlateRead => Tone.Plate,
        ActivityOutcome.EntryGranted => Tone.Success,
        ActivityOutcome.Exit => Tone.Exit,
        _ => Tone.Device   // AuthorityRevoked and anything new
    };

    /// <summary>The device's icon: the <c>d</c> of stroke paths on a 24 x 24 grid.</summary>
    public static string DeviceIcon(ActivityDeviceKind kind) => kind switch
    {
        ActivityDeviceKind.Camera => "M3 7h12v10H3zM15 10l6-3v10l-6-3",
        ActivityDeviceKind.FaceTerminal =>
            "M8 2h8a2 2 0 0 1 2 2v16a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2z" +
            "M15 9a3 3 0 1 1-6 0a3 3 0 0 1 6 0zM8 16c1-2 7-2 8 0",
        ActivityDeviceKind.Anpr =>
            "M3 13l2-5h14l2 5v5H3zM8.5 18a1.5 1.5 0 1 1-3 0a1.5 1.5 0 0 1 3 0z" +
            "M18.5 18a1.5 1.5 0 1 1-3 0a1.5 1.5 0 0 1 3 0z",
        ActivityDeviceKind.CardReader =>
            "M5 6h14a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2zM3 10h18",
        _ => "M6 21V4a1 1 0 0 1 1-1h10a1 1 0 0 1 1 1v17M4 21h16M14 12h.01"
    };

    public static string DeviceKindLabel(ActivityDeviceKind kind) => kind switch
    {
        ActivityDeviceKind.Camera => "Camera",
        ActivityDeviceKind.FaceTerminal => "Face terminal",
        ActivityDeviceKind.Anpr => "Number-plate camera",
        ActivityDeviceKind.CardReader => "Card reader",
        _ => "Access device"
    };

    // ---- a record's words ----------------------------------------------

    /// <summary>The time on a card: the clock for today, with the date for an older record.</summary>
    public static string TimeLabel(DateTime timestampLocal, DateTime nowLocal) =>
        timestampLocal.Date == nowLocal.Date
            ? timestampLocal.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
            : timestampLocal.ToString("dd MMM HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Two letters for the box that stands in for a missing snapshot; "?" for nobody known.</summary>
    public static string Initials(ActivityRecordDto record)
    {
        if (record.SubjectKind != ActivitySubjectKind.Person)
            return "?";

        var letters = record.DisplayName
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(word => char.IsLetter(word[0]))
            .Take(2)
            .Select(word => char.ToUpperInvariant(word[0]))
            .ToArray();
        return letters.Length == 0 ? "?" : new string(letters);
    }

    /// <summary>The route of the record's snapshot or crop; null when there is none to load.</summary>
    public static string? EvidenceUrl(ActivityRecordDto record) =>
        string.IsNullOrEmpty(record.EvidenceFile)
            ? null
            : (record.IsFaceRecord ? "/snapshots/" : "/plate-snapshots/") + Uri.EscapeDataString(record.EvidenceFile);

    /// <summary>
    /// P4 (owner's note): the direction only where it means something: an
    /// entry or exit record, a plate read (the vehicle entry and exit record
    /// is built from it), or a sighting from a camera whose role sets a
    /// direction (a gate camera). Never the stored default "Entry" of an
    /// ordinary camera's sighting.
    /// </summary>
    public static bool ShowsDirection(ActivityRecordDto record, IEnumerable<CameraDevice> cameras)
    {
        if (string.IsNullOrWhiteSpace(record.Direction))
            return false;
        if (record.Panel == ActivityPanelKind.Access || !record.IsFaceRecord)
            return true;

        var camera = cameras.FirstOrDefault(c => string.Equals(c.Name, record.SourceDeviceId, StringComparison.OrdinalIgnoreCase));
        return camera != null && SetsDirection(camera);
    }

    /// <summary>A camera whose role sets a direction: a face terminal, an AI gate, or one allowed to make entry and exit records.</summary>
    public static bool SetsDirection(CameraDevice camera) =>
        camera.IsEntryExitSource ||
        string.Equals(camera.OperationalPurpose, CameraOperationalPurpose.FaceAccess, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(camera.OperationalPurpose, CameraOperationalPurpose.AiEntryExit, StringComparison.OrdinalIgnoreCase);

    /// <summary>The card's fields, in order; a field without a value is left out, and so is a direction that means nothing.</summary>
    public static IReadOnlyList<(string Label, string Value)> Fields(ActivityRecordDto record, IEnumerable<CameraDevice> cameras)
    {
        var fields = new List<(string, string)>();

        static void Add(List<(string, string)> list, string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                list.Add((label, value.Trim()));
        }

        if (record.IsFaceRecord)
        {
            Add(fields, "Person type", record.PersonType);
            Add(fields, "Registration no", record.RegistrationNo);
        }
        if (ShowsDirection(record, cameras))
            Add(fields, "Direction", record.Direction);
        Add(fields, "Device", record.DeviceName);
        return fields;
    }

    /// <summary>The drawer's fields: everything on the card, with the full time and the kind of record.</summary>
    public static IReadOnlyList<(string Label, string Value)> DetailFields(ActivityRecordDto record, IEnumerable<CameraDevice> cameras)
    {
        var fields = new List<(string, string)>
        {
            (record.IsFaceRecord ? "Name" : "Plate", record.DisplayName),
            ("Outcome", record.OutcomeLabel),
            ("Time", record.TimestampLocal.ToString("dd MMM yyyy, HH:mm:ss", CultureInfo.InvariantCulture)),
            ("Record", RecordKind(record))
        };
        fields.AddRange(Fields(record, cameras));
        fields.Add(("Device kind", DeviceKindLabel(record.DeviceKind)));
        return fields;
    }

    /// <summary>The kind of record in plain words (P4: "Observation" was a developer word).</summary>
    public static string RecordKind(ActivityRecordDto record) =>
        record.Panel == ActivityPanelKind.Access ? "Entry or exit record"
        : record.IsFaceRecord ? "Camera sighting"
        : "Plate read";

    /// <summary>Next to the Pause button while live is paused: "Paused · 3 new".</summary>
    public static string PausedLine(int waiting) => $"Paused \u00B7 {waiting} new";

    /// <summary>
    /// The alert box, only when it matters: watchlist, identity unverified,
    /// access authority revoked, or a TEST record.
    /// <para>
    /// UI-3: the watchlist line names something the reader can do. An account
    /// that may open the Alerts page is told to check the alert; any other
    /// (a Viewer, or no role) is told to tell a supervisor.
    /// </para>
    /// </summary>
    public static IReadOnlyList<ActivityNotice> Notices(ActivityRecordDto record, string? role)
    {
        var notices = new List<ActivityNotice>();
        if (record.IsSimulated)
            notices.Add(new(Tone.Device, $"{DataIntegrity.TestLabel}: made by the testing tools. Not a real record."));
        if (record.IsWatchlist || record.Outcome == ActivityOutcome.WatchlistPlate)
        {
            string next = NavigationModel.CanOpen(NavigationModel.AlertsRoute, role)
                ? WatchlistCheckAlert
                : WatchlistTellSupervisor;
            notices.Add(new(Tone.Danger, record.IsFaceRecord
                ? $"On the watchlist. {next}"
                : $"This plate is on the watchlist. {next}"));
        }
        if (record.Outcome == ActivityOutcome.IdentityUnverified)
            notices.Add(new(Tone.Warning, "Identity unverified: the system could not be sure who this is, so it gave no name."));
        if (record.AuthorityRevoked)
            notices.Add(new(Tone.Device, "Access authority was revoked after this sighting. It stays as history."));
        return notices;
    }

    /// <summary>
    /// The links under a record, only to pages the role may open
    /// (<see cref="NavigationModel.CanOpen"/>). "Create incident" is for
    /// Admin and Operator only: a Viewer may read incidents, not open one.
    /// </summary>
    public static IReadOnlyList<ActivityLink> Links(ActivityRecordDto record, string? role)
    {
        var links = new List<ActivityLink>();

        void Offer(string label, string route, string href)
        {
            if (NavigationModel.CanOpen(route, role))
                links.Add(new ActivityLink(label, href));
        }

        if (!record.IsFaceRecord)
        {
            Offer("Open vehicles", "/vehicles", "/vehicles");
            if (record.Outcome == ActivityOutcome.WatchlistPlate)
                Offer("Open alerts", "/alerts", "/alerts");
            return links;
        }

        if (record.SubjectKind == ActivitySubjectKind.Person)
        {
            string find = string.IsNullOrWhiteSpace(record.RegistrationNo) ? record.DisplayName : record.RegistrationNo;
            Offer("Open person", "/persons", "/persons?q=" + Uri.EscapeDataString(find));
        }
        else if (record.SubjectKind == ActivitySubjectKind.Unknown)
        {
            Offer("Review unknown faces", "/unknowns", "/unknowns");
        }

        if (record.IsWatchlist)
            Offer("Open alerts", "/alerts", "/alerts");

        if (AccessControl.CanManage(role))
            Offer("Create incident", "/incidents",
                "/incidents?accessLogId=" + record.RowId.ToString(CultureInfo.InvariantCulture));

        return links;
    }

    /// <summary>
    /// UI-PLAN P4: a link to one record on this page (the top bar's "Recent activity"
    /// rows). The page opens the record's details when the record is in its list.
    /// </summary>
    public static string RecordLink(string key) => "/activity?record=" + Uri.EscapeDataString(key);

    /// <summary>The record a <see cref="RecordLink"/> names, or null when the list does not hold it.</summary>
    public static ActivityRecordDto? FindRecord(IEnumerable<ActivityRecordDto> records, string? key) =>
        string.IsNullOrWhiteSpace(key)
            ? null
            : records.FirstOrDefault(record => string.Equals(record.Key, key, StringComparison.Ordinal));

    /// <summary>What a screen reader hears for the button that opens a record.</summary>
    public static string OpenLabel(ActivityRecordDto record, DateTime nowLocal) =>
        $"{record.DisplayName}, {record.OutcomeLabel}, {record.DeviceName}, {TimeLabel(record.TimestampLocal, nowLocal)}. Open details.";

    /// <summary>The table's footer: "Showing X of Y today".</summary>
    public static string FooterLine(int shown, int today)
    {
        if (shown == 0 && today == 0) return "Nothing today";
        return today >= shown
            ? $"Showing {shown} of {today} today"
            : $"Showing the newest {shown}; {today} today";
    }
}
