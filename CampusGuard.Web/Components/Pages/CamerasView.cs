using System.Globalization;
using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Cameras.Queries;
using CampusGuard.Core.Application.Dashboard;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Hardware;
using CampusGuard.Web.Components.UI;

namespace CampusGuard.Web.Components.Pages;

/// <summary>
/// UI P1: the place parts a stored camera name carries after its display name:
/// "Main Gate [Group: Main Gates | Bldg: Gate 1 | Floor: Ground | Dept: Security]".
/// Records, health rows and control-room assignments are keyed by the whole stored
/// name, so the page reads it and the form writes it the one way. An empty part
/// stays empty: nothing is invented.
/// </summary>
public sealed record CameraPlace(string DisplayName, string Group, string Building, string Floor, string Department)
{
    /// <summary>The characters the stored name is read on: refused in every name and place field.</summary>
    public static readonly char[] Reserved = ['[', ']', '|', ':'];

    public bool IsEmpty =>
        Group.Length == 0 && Building.Length == 0 && Floor.Length == 0 && Department.Length == 0;

    public static CameraPlace Parse(string? storedName)
    {
        string raw = storedName ?? "";
        string group = "", building = "", floor = "", department = "";

        int open = raw.IndexOf('[');
        string display = (open >= 0 ? raw[..open] : raw).Trim();
        if (open >= 0)
        {
            string meta = raw[(open + 1)..];
            int close = meta.IndexOf(']');
            if (close >= 0) meta = meta[..close];

            foreach (string segment in meta.Split('|'))
            {
                int colon = segment.IndexOf(':');
                if (colon < 0) continue;

                string key = segment[..colon].Trim().ToLowerInvariant();
                string value = segment[(colon + 1)..].Trim();
                switch (key)
                {
                    case "group": group = value; break;
                    case "bldg": building = value; break;
                    case "floor": floor = value; break;
                    case "dept": department = value; break;
                }
            }
        }

        if (display.Length == 0) display = raw.Trim();
        return new CameraPlace(display, group, building, floor, department);
    }

    /// <summary>
    /// The stored name: the display name alone when no place part is filled, else all four
    /// keys (an empty one stays empty), as every reader of the name expects " [Group:".
    /// </summary>
    public string Compose()
    {
        string name = DisplayName.Trim();
        if (IsEmpty) return name;
        return $"{name} [Group: {Group.Trim()} | Bldg: {Building.Trim()} | Floor: {Floor.Trim()} | Dept: {Department.Trim()}]";
    }

    /// <summary>The place under the camera's name: the filled parts that differ, each once.</summary>
    public string Line
    {
        get
        {
            var parts = new List<string>();
            foreach (string part in new[] { Building, Floor, Group, Department })
            {
                string value = part.Trim();
                if (value.Length == 0) continue;
                if (string.Equals(value, DisplayName, StringComparison.OrdinalIgnoreCase)) continue;
                if (parts.Any(seen => string.Equals(seen, value, StringComparison.OrdinalIgnoreCase))) continue;
                parts.Add(value);
            }

            return string.Join(" · ", parts);
        }
    }

    public static bool HasReserved(string? value) =>
        !string.IsNullOrEmpty(value) && value.IndexOfAny(Reserved) >= 0;
}

/// <summary>One camera as the list shows it.</summary>
public sealed record CameraRow(
    CameraDto Camera,
    CameraPlace Place,
    CameraTileState State,
    DateTime? SinceUtc,
    DeviceHealth? Health,
    int SightingsToday,
    ActivityRecordDto? NewestPicture)
{
    public int Id => Camera.Id;

    public string Name => Place.DisplayName;

    /// <summary>When the Worker last decoded a picture from the camera; null when it never did.</summary>
    public DateTime? LastPictureUtc => Health?.LastFrameUtc;

    public bool WatchesFaces => CamerasView.WatchesFaces(Camera.Purpose);

    public bool WatchesPlates => CamerasView.WatchesPlates(Camera.Purpose);
}

/// <summary>
/// UI P1: the words and rules of /cameras, kept pure so the tests can read them. The
/// camera's state comes from <see cref="CameraTiles.StateOf(string, bool, DeviceHealth?, HealthBannerSnapshot, DateTime)"/>,
/// the one rule the Overview, Live and the top bar use.
/// </summary>
public static class CamerasView
{
    public const string PageTitle = "Cameras & devices";
    public const string AddCamera = "Add camera";
    public const string Refresh = "Refresh";
    public const string SearchHint = "Search name, place or address";
    public const string MoreFilters = "More filters";
    public const string ClearFilters = "Clear filters";
    public const string AllRoles = "Every role";
    public const string TableLabel = "Cameras";
    public const string TodayNote = "\"Today\" = sightings since midnight. Open a camera for its picture, settings and sightings.";

    public const string NoCamerasTitle = "No cameras yet";
    public const string NoCamerasLine = "Add a camera to start watching. You need its address and a view-only account.";
    public const string AddFirstCamera = "Add your first camera";
    public const string NoMatchTitle = "No camera matches";
    public const string NoMatchLine = "Nothing matches the search and the filters.";

    public const string NoPictureYet = "No picture yet";
    public const string LoadFailed = "The cameras could not be read. The list shows what was read last.";
    public const string CameraGone = "That camera is not in the list any more.";
    public const string IncidentCameraGone = "The camera this incident names is not in the list any more.";
    public const string NotAllowed = "Only an administrator can change cameras.";

    // ---- chips ---------------------------------------------------------------

    public const string ChipAll = "all";
    public const string ChipOnline = "online";
    public const string ChipOffline = "offline";
    public const string ChipWaiting = "waiting";
    public const string ChipTurnedOff = "off";
    public const string ChipUnknown = "unknown";
    public const string ChipFaces = "faces";
    public const string ChipPlates = "plates";

    public static readonly IReadOnlyList<string> Chips =
        [ChipAll, ChipOnline, ChipOffline, ChipWaiting, ChipTurnedOff, ChipUnknown, ChipFaces, ChipPlates];

    /// <summary>The chips with their counts over <paramref name="rows"/> (already searched).
    /// "Turned off" and "Not known" show only when a camera is in them.</summary>
    public static IReadOnlyList<ChipOption> ChipsFor(IReadOnlyList<CameraRow> rows)
    {
        var options = new List<ChipOption>
        {
            new(ChipAll, "All", rows.Count),
            new(ChipOnline, "Online", rows.Count(row => InChip(row, ChipOnline))),
            new(ChipOffline, "Offline", rows.Count(row => InChip(row, ChipOffline))),
            new(ChipWaiting, "Waiting", rows.Count(row => InChip(row, ChipWaiting)))
        };

        int off = rows.Count(row => InChip(row, ChipTurnedOff));
        if (off > 0) options.Add(new(ChipTurnedOff, "Turned off", off));

        int unknown = rows.Count(row => InChip(row, ChipUnknown));
        if (unknown > 0) options.Add(new(ChipUnknown, "Not known", unknown));

        options.Add(new(ChipFaces, "Faces", rows.Count(row => InChip(row, ChipFaces))));
        options.Add(new(ChipPlates, "Number plates", rows.Count(row => InChip(row, ChipPlates))));
        return options;
    }

    public static bool InChip(CameraRow row, string chip) => chip switch
    {
        ChipOnline => row.State == CameraTileState.Online,
        ChipOffline => row.State is CameraTileState.Offline or CameraTileState.NotResponding,
        ChipWaiting => row.State == CameraTileState.Waiting,
        ChipTurnedOff => row.State == CameraTileState.TurnedOff,
        ChipUnknown => row.State == CameraTileState.Unknown,
        ChipFaces => row.WatchesFaces,
        ChipPlates => row.WatchesPlates,
        _ => true
    };

    /// <summary>Name, place parts and the address (display form, never an account) hold the text.</summary>
    public static bool MatchesSearch(CameraRow row, string? search)
    {
        string term = search?.Trim() ?? "";
        if (term.Length == 0) return true;

        bool Has(string? value) => value?.Contains(term, StringComparison.OrdinalIgnoreCase) == true;
        return Has(row.Place.DisplayName) || Has(row.Place.Group) || Has(row.Place.Building) ||
               Has(row.Place.Floor) || Has(row.Place.Department) || Has(CameraSourceUrl.Display(row.Camera.Source));
    }

    public static bool MatchesRole(CameraRow row, string? role) =>
        string.IsNullOrEmpty(role) || string.Equals(row.Camera.OperationalPurpose, role, StringComparison.Ordinal);

    // ---- sort ----------------------------------------------------------------

    public const string SortStatus = "status";
    public const string SortName = "name";
    public const string SortPicture = "picture";

    public static IReadOnlyList<DataColumn> Columns { get; } =
    [
        new(SortStatus, "Status", "170px", Sortable: true),
        new(SortName, "Camera", null, Sortable: true),
        new("watches", "Watches for", "112px"),
        new(SortPicture, "Last picture", "104px", Sortable: true),
        new("today", "Today", "62px"),
        new("actions", "Actions", "124px", Hidden: true)
    ];

    /// <summary>Status: problems first (offline, not responding, waiting, not known), then online, then turned off.</summary>
    public static IReadOnlyList<CameraRow> Sort(IEnumerable<CameraRow> rows, string key, bool descending)
    {
        IOrderedEnumerable<CameraRow> ordered = key switch
        {
            SortName => descending
                ? rows.OrderByDescending(row => row.Name, StringComparer.OrdinalIgnoreCase)
                : rows.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase),
            SortPicture => descending
                ? rows.OrderBy(row => row.LastPictureUtc.HasValue).ThenBy(row => row.LastPictureUtc)
                : rows.OrderByDescending(row => row.LastPictureUtc.HasValue).ThenByDescending(row => row.LastPictureUtc),
            _ => descending
                ? rows.OrderByDescending(row => (int)row.State)
                : rows.OrderBy(row => (int)row.State)
        };

        return ordered.ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Id).ToList();
    }

    // ---- words of one camera -------------------------------------------------

    public static Tone ToneOf(CameraTileState state) => LiveView.ToneOf(state);

    public static string StatusLine(CameraRow row, DateTime nowLocal) =>
        CameraTiles.StatusLine(row.State, row.SinceUtc, nowLocal);

    /// <summary>The help line under the camera's picture: what the state means and what to do.</summary>
    public static string? HelpLine(CameraRow row, DateTime nowLocal) => row.State switch
    {
        CameraTileState.Waiting =>
            "Connecting to this camera. A new camera usually shows its first picture within a minute. " +
            "Still waiting after 2 minutes? Check the address and the account with Test connection.",
        CameraTileState.Offline => row.LastPictureUtc is DateTime last
            ? $"No picture since {Clock(last, nowLocal)}. Check that the camera has power and network, then use Test connection."
            : "This camera has not sent a picture. Check that it has power and network, then use Test connection.",
        CameraTileState.NotResponding =>
            "The camera stopped sending pictures. If they do not come back within a few minutes it is reported offline. Test connection checks it now.",
        CameraTileState.Unknown =>
            "The Vision Worker is not reporting, so this camera's state is not known. Check that it is running (System › Health).",
        CameraTileState.TurnedOff =>
            "Turned off. It does not watch or record until you turn it on again.",
        _ => null
    };

    public static Tone HelpTone(CameraTileState state) => state switch
    {
        CameraTileState.Offline => Tone.Danger,
        CameraTileState.NotResponding or CameraTileState.Unknown => Tone.Warning,
        CameraTileState.TurnedOff => Tone.Neutral,
        _ => Tone.Info
    };

    public static bool WatchesFaces(string? purpose) =>
        string.Equals(purpose, "Face", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(purpose, "Both", StringComparison.OrdinalIgnoreCase);

    public static bool WatchesPlates(string? purpose) =>
        string.Equals(purpose, "Plate", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(purpose, "Both", StringComparison.OrdinalIgnoreCase);

    public static string WatchesFor(string? purpose) => purpose switch
    {
        _ when string.Equals(purpose, "Plate", StringComparison.OrdinalIgnoreCase) => "Number plates",
        _ when string.Equals(purpose, "Both", StringComparison.OrdinalIgnoreCase) => "Faces + plates",
        _ => "Faces"
    };

    /// <summary>The seven roles in plain words.</summary>
    public static string RoleLabel(string? role) => role switch
    {
        CameraOperationalPurpose.FaceMonitoring => "Face monitoring",
        CameraOperationalPurpose.AccessVerification => "Beside a card reader (checks the face)",
        CameraOperationalPurpose.AiEntryExit => "Gate counting (entry and exit)",
        CameraOperationalPurpose.FaceAccess => "Face terminal at a door",
        CameraOperationalPurpose.RestrictedArea => "Restricted area",
        CameraOperationalPurpose.Anpr => "Number-plate camera",
        _ => "General camera (watch only)"
    };

    /// <summary>What the role does, in one line (the form's hint under the role).</summary>
    public static string RoleHint(string? role) => role switch
    {
        CameraOperationalPurpose.FaceMonitoring => "Recognises faces and records each sighting.",
        CameraOperationalPurpose.AccessVerification => "Checks the face of whoever uses the card reader it watches.",
        CameraOperationalPurpose.AiEntryExit => "Counts people in and out at a gate.",
        CameraOperationalPurpose.FaceAccess => "Lets people in by their face at a controlled door.",
        CameraOperationalPurpose.RestrictedArea => "Anyone not allowed in the area raises an alert.",
        CameraOperationalPurpose.Anpr => "Reads the number plates of vehicles.",
        _ => "Watches and records sightings. Nothing is decided by it."
    };

    public static string DirectionLabel(string? direction) =>
        string.Equals(direction, "Exit", StringComparison.OrdinalIgnoreCase) ? "Exit" : "Entry";

    public static string ConnectionLabel(string? source)
    {
        string clean = CameraSourceUrl.Split(source).Clean.Trim();
        if (int.TryParse(clean, NumberStyles.None, CultureInfo.InvariantCulture, out int index))
            return $"USB camera {index}";
        return CameraSourceUrl.IsNetwork(clean) ? "Network camera" : "Other video source";
    }

    public static bool IsUsb(string? source) =>
        int.TryParse(source?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out _);

    /// <summary>The address as the page may show it: no account, query credentials masked.</summary>
    public static string Address(string? source) => CameraSourceUrl.Redact(CameraSourceUrl.Display(source));

    /// <summary>"General camera (watch only) · Entry · no restricted area": the closed "More settings" note.</summary>
    public static string SettingsNote(CameraDto camera, string? areaName)
    {
        var parts = new List<string> { RoleLabel(camera.OperationalPurpose), DirectionLabel(camera.Direction) };
        if (string.Equals(camera.OperationalPurpose, CameraOperationalPurpose.RestrictedArea, StringComparison.Ordinal))
            parts.Add(areaName is { Length: > 0 } ? areaName : "no restricted area chosen");
        if (camera.IsEntryExitSource) parts.Add("counts as entry and exit");
        return string.Join(" · ", parts);
    }

    /// <summary>A role whose camera cannot work as set: the words of what to change. Null when it can.</summary>
    public static string? SetupProblem(CameraDto camera)
    {
        string role = camera.OperationalPurpose;
        if (role == CameraOperationalPurpose.Anpr && !WatchesPlates(camera.Purpose))
            return "A number-plate camera that watches only faces reads no plates. Set Watches for to Number plates or Both.";
        if (RoleNeedsFaces(role) && !WatchesFaces(camera.Purpose))
            return "This role works on faces, but the camera watches only number plates. Set Watches for to Faces or Both.";
        if (role == CameraOperationalPurpose.RestrictedArea && camera.RestrictedAreaId is not > 0)
            return "No restricted area is chosen, so nobody is checked against one. Choose the area in Edit.";
        if (role == CameraOperationalPurpose.AccessVerification && string.IsNullOrWhiteSpace(camera.AssociatedAccessPointId))
            return "No card reader is set, so no face is matched to a card. Type the reader in Edit.";
        return null;
    }

    public static bool RoleNeedsFaces(string? role) =>
        role is CameraOperationalPurpose.FaceMonitoring or CameraOperationalPurpose.AccessVerification or
            CameraOperationalPurpose.AiEntryExit or CameraOperationalPurpose.FaceAccess or CameraOperationalPurpose.RestrictedArea;

    // ---- times ---------------------------------------------------------------

    /// <summary>"12 s ago", "4 min ago", "2 h ago", "3 days ago"; "—" for never.</summary>
    public static string Ago(DateTime? utc, DateTime nowUtc)
    {
        if (utc is not DateTime when) return "—";
        var age = nowUtc - when;
        if (age < TimeSpan.Zero) age = TimeSpan.Zero;
        if (age.TotalSeconds < 60) return $"{(int)age.TotalSeconds} s ago";
        if (age.TotalMinutes < 60) return $"{(int)age.TotalMinutes} min ago";
        if (age.TotalHours < 48) return $"{(int)age.TotalHours} h ago";
        return $"{(int)age.TotalDays} days ago";
    }

    /// <summary>"15:32" today, "10 Dec 15:32" before.</summary>
    public static string Clock(DateTime utc, DateTime nowLocal)
    {
        var local = utc.ToLocalTime();
        return local.Date == nowLocal.Date
            ? local.ToString("HH:mm", CultureInfo.InvariantCulture)
            : local.ToString("dd MMM HH:mm", CultureInfo.InvariantCulture);
    }

    // ---- the header's line ---------------------------------------------------

    /// <summary>"6 cameras · 3 online · 1 offline · 1 waiting for first picture · 1 turned off".</summary>
    public static IReadOnlyList<TallyPart> Summary(IReadOnlyList<CameraRow> rows)
    {
        var parts = new List<TallyPart> { new(rows.Count, rows.Count == 1 ? "camera" : "cameras") };

        void Add(int count, string words, Tone? tone = null)
        {
            if (count > 0) parts.Add(new(count, words, tone));
        }

        Add(rows.Count(row => row.State == CameraTileState.Online), "online", Tone.Success);
        Add(rows.Count(row => row.State == CameraTileState.Offline), "offline", Tone.Danger);
        Add(rows.Count(row => row.State == CameraTileState.NotResponding), "not responding", Tone.Warning);
        Add(rows.Count(row => row.State == CameraTileState.Waiting), "waiting for first picture", Tone.Info);
        Add(rows.Count(row => row.State == CameraTileState.Unknown), "status not known");
        Add(rows.Count(row => row.State == CameraTileState.TurnedOff), "turned off");
        return parts;
    }

    // ---- turning off and removing -------------------------------------------

    public static string TurnOffQuestion(string name) => $"Turn off {name}?";

    public const string TurnOffWords = "It stops watching until you turn it on again. Its past sightings stay in the records.";

    public static string TurnOnQuestion(string name) => $"Turn on {name}?";

    public const string TurnOnWords = "It starts watching again within a few seconds.";

    public static string RemoveQuestion(string name) => $"Remove {name}?";

    public const string RemoveWords =
        "The camera leaves the list and stops watching. Its past sightings, alerts and plate reads stay in the records. " +
        "This cannot be undone: to bring it back, add the camera again.";

    // ---- the connection test ---------------------------------------------------

    /// <summary>The test's result in plain words. The validator's own text is never shown.</summary>
    public static string TestResult(RtspValidationResult result, bool usb, string? usbIndex)
    {
        if (result.Success)
            return result.Width > 0 && result.Height > 0
                ? $"Connected. Picture {result.Width} x {result.Height}."
                : "Connected.";

        string message = result.Message ?? "";
        bool Has(string text) => message.Contains(text, StringComparison.OrdinalIgnoreCase);

        if (usb)
            return $"USB camera {usbIndex?.Trim()} did not open. Check that it is plugged in and that no other program uses it.";
        if (Has("Authentication failed") || Has("401") || Has("Unauthorized"))
            return "The camera refused the account or password.";
        if (Has("404") || Has("not found"))
            return "The address was not found on the camera (404).";
        if (Has("no frame received"))
            return "The camera answered but sent no picture. Try the other stream, or close other viewers.";
        if (Has("Failed to decode"))
            return "The camera sent a picture that could not be read. Try the other stream.";
        if (Has("key ring") || Has("cannot be read"))
            return "The saved password cannot be read. Type the camera's password again.";
        if (Has("not in the URL query"))
            return "Put the account and password in their own fields, not in the address.";
        if (Has("empty"))
            return "Type the camera's address first.";
        return "The camera did not answer. Check the address and that the PC can reach it.";
    }
}
