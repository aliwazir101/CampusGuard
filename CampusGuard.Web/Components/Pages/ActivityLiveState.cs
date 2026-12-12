using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Activity.Queries;

namespace CampusGuard.Web.Components.Pages;

/// <summary>
/// UI-2: what the All activity page shows right now: the two lists, today's
/// counts, which records are new, and what arrived while live was paused.
/// The page loads a feed into it (<see cref="Load"/>) and offers it every
/// record the Worker pushes (<see cref="Offer"/>); this class applies the
/// same rules to both, so a pushed record lands where a loaded one would.
/// Pure: no clock, no database, no rendering. Not thread-safe; the page
/// calls it on its own render context only.
/// </summary>
public sealed class ActivityLiveState
{
    /// <summary>How long a record that just arrived keeps its NEW mark.</summary>
    public static readonly TimeSpan NewFor = TimeSpan.FromSeconds(10);

    private readonly List<ActivityRecordDto> _observations = [];
    private readonly List<ActivityRecordDto> _access = [];
    private readonly Dictionary<string, DateTime> _newUntil = new(StringComparer.Ordinal);
    private readonly HashSet<string> _counted = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pausedKeys = new(StringComparer.Ordinal);
    private Dictionary<ActivityDeviceKind, int> _todayByDevice = [];
    private HashSet<ActivityDeviceKind> _connected = [];
    private HashSet<ActivityDeviceKind> _outsideScope = [];
    private bool _loadedOnce;
    private int _unannouncedObservations;
    private int _unannouncedAccess;

    // ---- the user's choices: they decide what a pushed record may enter ----

    public int ObservationCount { get; set; } = GetActivityFeedQuery.DefaultCount;
    public int AccessCount { get; set; } = GetActivityFeedQuery.DefaultCount;

    /// <summary>The device chip; null = all devices.</summary>
    public ActivityDeviceKind? Device { get; set; }

    /// <summary>Test records are shown (an Admin asked for them).</summary>
    public bool IncludeSimulated { get; set; }

    // ---- what the page shows ----

    public IReadOnlyList<ActivityRecordDto> Observations => _observations;
    public IReadOnlyList<ActivityRecordDto> Access => _access;
    public int ObservationsToday { get; private set; }
    public int AccessToday { get; private set; }
    public bool Paused { get; private set; }

    /// <summary>Records that arrived while paused and are not shown yet.</summary>
    public int PausedNew => _pausedKeys.Count;

    /// <summary>The counts and devices the chips are built from.</summary>
    public ActivityFeedDto Counts => new(
        _observations, ObservationsToday, _access, AccessToday, _todayByDevice, _connected, _outsideScope);

    /// <summary>Today's records of both lists (the table's footer).</summary>
    public int Today => ObservationsToday + AccessToday;

    /// <summary>
    /// P4: the one table of the All activity page. Both lists as one, newest
    /// first (the query's order), cut to the Show count. Each list already
    /// holds the newest of its kind, so the newest of the two together are
    /// among them. The page reads both lists with the same count.
    /// </summary>
    public IReadOnlyList<ActivityRecordDto> Records() => _observations
        .Concat(_access)
        .OrderByDescending(record => record.TimestampLocal)
        .ThenByDescending(record => record.RowId)
        .ThenBy(record => record.Key, StringComparer.Ordinal)
        .Take(Math.Max(GetActivityFeedQuery.ClampCount(ObservationCount), GetActivityFeedQuery.ClampCount(AccessCount)))
        .ToList();

    public bool IsNew(string key) => _newUntil.ContainsKey(key);

    public ActivityRecordDto? Find(string key) =>
        _observations.FirstOrDefault(record => record.Key == key) ??
        _access.FirstOrDefault(record => record.Key == key);

    /// <summary>
    /// Replaces the lists and counts with what the query returned. A record
    /// that was not there before the reload is marked new (records the Web
    /// writes itself only ever arrive this way); the first load marks none.
    /// </summary>
    public void Load(ActivityFeedDto feed, DateTime now)
    {
        var before = _observations.Concat(_access).Select(record => record.Key).ToHashSet(StringComparer.Ordinal);

        _observations.Clear();
        _observations.AddRange(feed.Observations);
        _access.Clear();
        _access.AddRange(feed.Access);
        ObservationsToday = feed.ObservationsToday;
        AccessToday = feed.AccessToday;
        _todayByDevice = new Dictionary<ActivityDeviceKind, int>(feed.TodayByDevice);
        _connected = [.. feed.ConnectedDevices];
        _outsideScope = [.. feed.OutsideScopeDevices ?? new HashSet<ActivityDeviceKind>()];
        _counted.Clear();
        _pausedKeys.Clear();

        var shown = _observations.Concat(_access).ToList();
        if (_loadedOnce)
        {
            foreach (var record in shown.Where(record => !before.Contains(record.Key) && IsRecent(record, now)))
            {
                _newUntil[record.Key] = now + NewFor;
                Announce(record);
            }
        }
        _loadedOnce = true;

        var keys = shown.Select(record => record.Key).ToHashSet(StringComparer.Ordinal);
        foreach (string gone in _newUntil.Keys.Where(key => !keys.Contains(key)).ToList())
            _newUntil.Remove(gone);
    }

    /// <summary>
    /// A record the Worker pushed. Applies the simulated rule and the device
    /// chip, drops a duplicate by key, inserts the record at its place
    /// (newest first, so normally on top) and trims the panel to its Top N.
    /// While paused nothing is inserted: the record is only counted.
    /// </summary>
    /// <returns>True when what the page shows has changed.</returns>
    public bool Offer(ActivityRecordDto record, DateTime now)
    {
        if (record.IsSimulated && !IncludeSimulated)
            return false;
        if (Find(record.Key) != null)
            return false;

        bool passesChip = !Device.HasValue || record.DeviceKind == Device.Value;

        if (Paused)
            return passesChip && _pausedKeys.Add(record.Key);

        bool changed = false;

        // Today's counts: once per record, whatever the chip (the chips show every kind).
        if (record.TimestampLocal.Date == now.Date && _counted.Add(record.Key))
        {
            _todayByDevice[record.DeviceKind] = _todayByDevice.GetValueOrDefault(record.DeviceKind) + 1;
            _connected.Add(record.DeviceKind);
            if (passesChip)
            {
                if (record.Panel == ActivityPanelKind.Access) AccessToday++;
                else ObservationsToday++;
            }
            changed = true;
        }

        if (!passesChip)
            return changed;

        var list = record.Panel == ActivityPanelKind.Access ? _access : _observations;
        int limit = GetActivityFeedQuery.ClampCount(record.Panel == ActivityPanelKind.Access ? AccessCount : ObservationCount);

        int at = list.FindIndex(existing => IsNewer(record, existing));
        if (at < 0)
            at = list.Count;
        if (at >= limit)
            return changed;      // older than everything shown: not in the Top N

        list.Insert(at, record);
        if (list.Count > limit)
        {
            foreach (var dropped in list.Skip(limit))
                _newUntil.Remove(dropped.Key);
            list.RemoveRange(limit, list.Count - limit);
        }

        _newUntil[record.Key] = now + NewFor;
        Announce(record);
        return true;
    }

    /// <summary>Takes the NEW mark off records that have had it long enough.</summary>
    /// <returns>True when a mark was removed.</returns>
    public bool Expire(DateTime now)
    {
        var expired = _newUntil.Where(pair => pair.Value <= now).Select(pair => pair.Key).ToList();
        foreach (string key in expired)
            _newUntil.Remove(key);
        return expired.Count > 0;
    }

    /// <summary>Stops inserting. Records that arrive are counted until <see cref="Resume"/>.</summary>
    public void Pause() => Paused = true;

    /// <summary>Ends the pause and clears its count. The page reloads right after.</summary>
    public void Resume()
    {
        Paused = false;
        _pausedKeys.Clear();
    }

    /// <summary>
    /// What arrived since the last call, for the one status line a screen
    /// reader hears ("3 new observations"); empty when nothing did.
    /// </summary>
    public string TakeAnnouncement()
    {
        string text = Announcement(_unannouncedObservations, _unannouncedAccess);
        _unannouncedObservations = 0;
        _unannouncedAccess = 0;
        return text;
    }

    public static string Announcement(int observations, int access)
    {
        var parts = new List<string>(2);
        if (observations > 0)
            parts.Add(observations == 1 ? "1 new observation" : $"{observations} new observations");
        if (access > 0)
            parts.Add(access == 1 ? "1 new access record" : $"{access} new access records");
        return string.Join(", ", parts);
    }

    private void Announce(ActivityRecordDto record)
    {
        if (record.Panel == ActivityPanelKind.Access) _unannouncedAccess++;
        else _unannouncedObservations++;
    }

    // A reload can bring in an old record (a larger Top N, another chip): only a fresh one is "new".
    private static bool IsRecent(ActivityRecordDto record, DateTime now) =>
        record.TimestampLocal >= now.AddMinutes(-2);

    // The query's order: newest first, then the higher row id.
    private static bool IsNewer(ActivityRecordDto candidate, ActivityRecordDto existing) =>
        candidate.TimestampLocal > existing.TimestampLocal ||
        (candidate.TimestampLocal == existing.TimestampLocal && candidate.RowId > existing.RowId);
}
