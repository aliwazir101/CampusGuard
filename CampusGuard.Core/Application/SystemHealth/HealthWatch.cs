using System.Globalization;
using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Core.Application.SystemHealth;

/// <summary>
/// OPS-2c (D7): the alert rules that carry a threshold. The rows live in
/// <c>AlertRules</c> (seeded by the Worker, edited by Admins on /alerts); these
/// defaults apply when a row is missing or holds no usable threshold.
/// </summary>
public static class HealthAlertRules
{
    public const string CameraOffline = "CameraOffline";
    public const string WorkerStale = "WorkerStale";
    public const string DashboardUnreachable = "DashboardUnreachable";

    public const int DefaultCameraOfflineMinutes = 5;
    public const int DefaultWorkerStaleMinutes = 3;
    public const int DefaultDashboardUnreachableMinutes = 5;

    public const int MinThresholdMinutes = 1;
    public const int MaxThresholdMinutes = 1440;

    public static readonly IReadOnlyList<string> ThresholdRules =
        new[] { CameraOffline, WorkerStale, DashboardUnreachable };

    public static bool HasThreshold(string? ruleKey) =>
        ThresholdRules.Any(rule => string.Equals(rule, ruleKey, StringComparison.OrdinalIgnoreCase));

    public static int DefaultThresholdMinutes(string ruleKey) => ruleKey switch
    {
        _ when string.Equals(ruleKey, WorkerStale, StringComparison.OrdinalIgnoreCase) => DefaultWorkerStaleMinutes,
        _ when string.Equals(ruleKey, DashboardUnreachable, StringComparison.OrdinalIgnoreCase) => DefaultDashboardUnreachableMinutes,
        _ => DefaultCameraOfflineMinutes
    };

    /// <summary>
    /// The stored threshold clamped to 1..1440 minutes. A rule row without one
    /// (0, as rules without a threshold store it) uses the fallback.
    /// </summary>
    public static int EffectiveThresholdMinutes(int? storedMinutes, int fallbackMinutes) =>
        Math.Clamp(storedMinutes is > 0 ? storedMinutes.Value : fallbackMinutes, MinThresholdMinutes, MaxThresholdMinutes);

    public static bool IsValidThreshold(int? minutes) =>
        minutes is >= MinThresholdMinutes and <= MaxThresholdMinutes;
}

/// <summary>
/// OPS-2c (D9): Windows Application Event Log IDs. Site IT can attach a Task
/// Scheduler action to them. Restored = opened + 100.
/// </summary>
public static class HealthEventIds
{
    public const int WorkerStale = 1001;
    public const int CameraOffline = 1002;
    public const int DashboardUnreachable = 1003;
    public const int WorkerRestored = 1101;
    public const int CameraRestored = 1102;
    public const int DashboardRestored = 1103;

    public static int Opened(HealthEpisodeKind kind) => kind switch
    {
        HealthEpisodeKind.WorkerStale => WorkerStale,
        HealthEpisodeKind.CameraOffline => CameraOffline,
        _ => DashboardUnreachable
    };

    public static int Restored(HealthEpisodeKind kind) => Opened(kind) + 100;
}

public enum HealthEpisodeKind
{
    WorkerStale,
    CameraOffline,
    DashboardUnreachable
}

/// <summary>
/// One outage of one subject. Its key is built only from the kind, the subject
/// and the start (whole UTC seconds), so every process and every restart that
/// sees the same outage computes the same key: one Alerts row and one email per
/// episode (<c>health:&lt;kind&gt;:&lt;subject&gt;:&lt;startUtc&gt;</c>).
/// </summary>
public sealed record HealthEpisode
{
    public HealthEpisode(HealthEpisodeKind kind, string subject, DateTime startUtc)
    {
        Kind = kind;
        Subject = subject ?? "";
        StartUtc = HealthTime.ToWholeSecondUtc(startUtc);
    }

    public HealthEpisodeKind Kind { get; }
    public string Subject { get; }
    public DateTime StartUtc { get; }

    public string RuleKey => Kind switch
    {
        HealthEpisodeKind.WorkerStale => HealthAlertRules.WorkerStale,
        HealthEpisodeKind.CameraOffline => HealthAlertRules.CameraOffline,
        _ => HealthAlertRules.DashboardUnreachable
    };

    public string Key =>
        $"health:{Token(Kind)}:{Subject}:{StartUtc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)}";

    public string RestoredKey => Key + ":restored";

    /// <summary>The marker appended to the Alerts row message; how a later process finds the row.</summary>
    public static string Marker(string key) => "[" + key + "]";

    public static string Token(HealthEpisodeKind kind) => kind switch
    {
        HealthEpisodeKind.WorkerStale => "worker-stale",
        HealthEpisodeKind.CameraOffline => "camera-offline",
        _ => "dashboard-unreachable"
    };
}

internal static class HealthTime
{
    // SQLite text can come back as Local; compare instants, never wall-clock fields.
    public static DateTime AsUtc(DateTime value) => value.Kind == DateTimeKind.Local
        ? value.ToUniversalTime()
        : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    public static DateTime ToWholeSecondUtc(DateTime value)
    {
        DateTime utc = AsUtc(value);
        return new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
    }
}

/// <summary>The Web's view of the Vision Worker heartbeat.</summary>
public sealed record WorkerHealthAssessment(
    bool ConditionOpen,
    bool AlertDue,
    bool ReportedStop,
    HealthEpisode? Episode,
    DateTime? LastSeenUtc)
{
    public static readonly WorkerHealthAssessment NoHeartbeat = new(false, false, false, null, null);
}

public enum HealthBannerSeverity
{
    Critical,
    Warning
}

public sealed record HealthBannerItem(
    HealthBannerSeverity Severity,
    HealthEpisodeKind Kind,
    string Subject,
    string Title,
    string Detail,
    DateTime SinceUtc);

public sealed record HealthBannerSnapshot(
    DateTime EvaluatedUtc,
    WorkerHealthAssessment Worker,
    IReadOnlyList<HealthBannerItem> Items)
{
    public static readonly HealthBannerSnapshot Empty =
        new(DateTime.MinValue, WorkerHealthAssessment.NoHeartbeat, Array.Empty<HealthBannerItem>());

    /// <summary>
    /// Admins (unscoped) see every item. Scoped users see the Worker item and the
    /// cameras in their scope; no scope (not signed in, or unreadable) sees only
    /// the Worker item.
    /// </summary>
    public IReadOnlyList<HealthBannerItem> VisibleTo(UserScope? scope) => Items
        .Where(item => item.Kind != HealthEpisodeKind.CameraOffline ||
                       (scope is not null && scope.AllowsCamera(item.Subject)))
        .ToList();
}

/// <summary>
/// OPS-2c pure health-watch rules (D7). No I/O: callers pass the DeviceHealth rows
/// and the clock, so the rules are deterministic and testable.
/// </summary>
public static class HealthWatchPolicy
{
    public const string WorkerSubject = "vision-worker";
    public const string DashboardSubject = "dashboard";

    /// <summary>
    /// A condition must be seen for this long by the process that judges it (or
    /// for the threshold, when that is shorter) before it alerts or shows. After
    /// a restart an old outage start alone never raises at once.
    /// </summary>
    public static readonly TimeSpan MinimumObservation = TimeSpan.FromSeconds(60);

    /// <summary>A streaming camera persists its last frame time at least every ~30 s.</summary>
    public const int CameraNoFrameAfterSeconds = SystemHealthPolicy.CameraWarningAfterSeconds;

    public static TimeSpan Threshold(int thresholdMinutes) => TimeSpan.FromMinutes(
        Math.Clamp(thresholdMinutes, HealthAlertRules.MinThresholdMinutes, HealthAlertRules.MaxThresholdMinutes));

    public static TimeSpan ObservationFor(TimeSpan threshold) =>
        threshold < MinimumObservation ? threshold : MinimumObservation;

    /// <summary>
    /// Worker stale (rule WorkerStale): the condition opens when the Worker reported
    /// a stop, or its heartbeat is older than min(threshold, 120 s); the alert is due
    /// once the heartbeat is older than the threshold. The episode starts at the
    /// last heartbeat, so restarts of the Web compute the same key. No row at all is
    /// not a condition (nothing is known).
    /// </summary>
    public static WorkerHealthAssessment AssessWorker(DeviceHealth? worker, DateTime nowUtc, int thresholdMinutes)
    {
        if (worker is null)
            return WorkerHealthAssessment.NoHeartbeat;

        DateTime lastSeen = HealthTime.AsUtc(worker.LastSeenUtc);
        TimeSpan age = HealthTime.AsUtc(nowUtc) - lastSeen;
        if (age < TimeSpan.Zero) age = TimeSpan.Zero;

        TimeSpan threshold = Threshold(thresholdMinutes);
        TimeSpan bannerAfter = TimeSpan.FromSeconds(Math.Min(
            threshold.TotalSeconds, SystemHealthPolicy.ServiceCriticalAfterSeconds));

        bool reportedStop = !worker.IsOnline;
        bool open = reportedStop || age > bannerAfter;
        if (!open)
            return new WorkerHealthAssessment(false, false, false, null, lastSeen);

        return new WorkerHealthAssessment(
            true,
            age >= threshold,
            reportedStop,
            new HealthEpisode(HealthEpisodeKind.WorkerStale, WorkerSubject, lastSeen),
            lastSeen);
    }

    /// <summary>
    /// Whether a camera row shows an outage: no frame for 90 s (when a frame time is
    /// known), an explicit offline row, or a row the Worker stopped refreshing.
    /// </summary>
    public static bool IsCameraOutage(DeviceHealth row, DateTime nowUtc)
    {
        DateTime now = HealthTime.AsUtc(nowUtc);
        if (row.LastFrameUtc is DateTime lastFrame &&
            (now - HealthTime.AsUtc(lastFrame)).TotalSeconds > CameraNoFrameAfterSeconds)
            return true;
        if (!row.IsOnline)
            return true;
        return (now - HealthTime.AsUtc(row.LastSeenUtc)).TotalSeconds > SystemHealthPolicy.CameraCriticalAfterSeconds;
    }
}

/// <summary>
/// The banner's state across refreshes (one instance per Web process): when it
/// first saw each camera outage. While the Worker condition is open every camera
/// is unknown, so no camera item shows (no per-camera storm).
/// </summary>
public sealed class HealthBannerTracker
{
    private readonly Dictionary<string, DateTime> _cameraFirstSeenUtc = new(StringComparer.OrdinalIgnoreCase);

    public HealthBannerSnapshot Evaluate(
        DeviceHealth? worker,
        IEnumerable<string> enabledCameraNames,
        IEnumerable<DeviceHealth> rows,
        DateTime nowUtc,
        int workerThresholdMinutes,
        int cameraThresholdMinutes)
    {
        DateTime now = HealthTime.AsUtc(nowUtc);
        var items = new List<HealthBannerItem>();
        var workerState = HealthWatchPolicy.AssessWorker(worker, now, workerThresholdMinutes);

        if (workerState.ConditionOpen)
        {
            _cameraFirstSeenUtc.Clear();
            items.Add(new HealthBannerItem(
                HealthBannerSeverity.Critical,
                HealthEpisodeKind.WorkerStale,
                HealthWatchPolicy.WorkerSubject,
                workerState.ReportedStop ? "Vision Worker stopped" : "Vision Worker not responding",
                "Recognition, plate reading and camera alerts are not running. Camera states are unknown.",
                workerState.LastSeenUtc ?? now));
            return new HealthBannerSnapshot(now, workerState, items);
        }

        var byName = new Dictionary<string, DeviceHealth>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            if (string.Equals(row.DeviceType, "Camera", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(row.DeviceId))
                byName[row.DeviceId] = row;
        }

        TimeSpan threshold = HealthWatchPolicy.Threshold(cameraThresholdMinutes);
        TimeSpan observation = HealthWatchPolicy.ObservationFor(threshold);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string name in enabledCameraNames)
        {
            if (string.IsNullOrWhiteSpace(name) || !seen.Add(name))
                continue;
            if (!byName.TryGetValue(name, out var row) || !HealthWatchPolicy.IsCameraOutage(row, now))
            {
                _cameraFirstSeenUtc.Remove(name);
                continue;
            }

            if (!_cameraFirstSeenUtc.TryGetValue(name, out DateTime firstSeen))
            {
                firstSeen = now;
                _cameraFirstSeenUtc[name] = now;
            }

            DateTime since = row.LastFrameUtc is DateTime lastFrame ? HealthTime.AsUtc(lastFrame) : firstSeen;
            if (now - since < threshold || now - firstSeen < observation)
                continue;

            // The subject keeps the stored name (scope and episode keys use it); the title
            // shows the display name, without "[Group: ...]", as every page does (UI-4b).
            items.Add(new HealthBannerItem(
                HealthBannerSeverity.Warning,
                HealthEpisodeKind.CameraOffline,
                name,
                $"Camera {ActivityDevices.DisplayName(name)} offline",
                row.LastFrameUtc is null ? "No frame received yet." : "No frame received since the time shown.",
                since));
        }

        foreach (string stale in _cameraFirstSeenUtc.Keys.Where(key => !seen.Contains(key)).ToList())
            _cameraFirstSeenUtc.Remove(stale);

        return new HealthBannerSnapshot(now, workerState, items);
    }
}

/// <summary>
/// OPS-2c camera outage clock (one per camera loop in the Worker). The outage
/// starts at the last delivered frame (persisted as DeviceHealth.LastFrameUtc, so
/// a Worker restart keeps it) or, with no frame known, at the first offline
/// observation. All three offline paths (connection failed, capture stalled,
/// frame stream stopped) call <see cref="ObserveOffline"/>; a bare reconnect does
/// not end the outage, only a frame does.
/// </summary>
public sealed class CameraOutageClock
{
    public CameraOutageClock(string cameraName, DateTime? persistedLastFrameUtc)
    {
        CameraName = cameraName ?? "";
        LastFrameUtc = persistedLastFrameUtc is DateTime value ? HealthTime.AsUtc(value) : null;
    }

    public string CameraName { get; }
    public DateTime? LastFrameUtc { get; private set; }
    public HealthEpisode? Outage { get; private set; }
    public DateTime? FirstObservedUtc { get; private set; }
    public bool Alerted { get; private set; }

    public HealthEpisode ObserveOffline(DateTime nowUtc)
    {
        if (Outage is null)
        {
            DateTime now = HealthTime.AsUtc(nowUtc);
            Outage = new HealthEpisode(HealthEpisodeKind.CameraOffline, CameraName, LastFrameUtc ?? now);
            FirstObservedUtc = now;
            Alerted = false;
        }
        return Outage;
    }

    /// <summary>
    /// Due once the outage is older than the threshold AND this process has seen it
    /// for min(threshold, 60 s): a restart after a long outage alerts after a
    /// minute, never on the first failed connect.
    /// </summary>
    public bool IsAlertDue(DateTime nowUtc, int thresholdMinutes)
    {
        if (Outage is null || Alerted || FirstObservedUtc is not DateTime firstObserved)
            return false;
        DateTime now = HealthTime.AsUtc(nowUtc);
        TimeSpan threshold = HealthWatchPolicy.Threshold(thresholdMinutes);
        return now - Outage.StartUtc >= threshold &&
               now - firstObserved >= HealthWatchPolicy.ObservationFor(threshold);
    }

    public void MarkAlerted()
    {
        if (Outage is not null)
            Alerted = true;
    }

    /// <summary>Records a delivered frame; ends an open outage and returns it.</summary>
    public CameraOutageEnd? ObserveFrame(DateTime frameUtc)
    {
        DateTime frame = frameUtc.Kind == DateTimeKind.Utc ? frameUtc : HealthTime.AsUtc(frameUtc);
        LastFrameUtc = frame;
        if (Outage is null)
            return null;

        var end = new CameraOutageEnd(Outage, Alerted, frame - Outage.StartUtc);
        Outage = null;
        FirstObservedUtc = null;
        Alerted = false;
        return end;
    }
}

public sealed record CameraOutageEnd(HealthEpisode Episode, bool AlertedHere, TimeSpan Duration);

public enum HealthConditionChange
{
    None,
    AlertDue,
    Closed
}

public readonly record struct HealthConditionStep(
    HealthConditionChange Change,
    HealthEpisode? Episode,
    bool WasAlerted,
    TimeSpan Duration);

/// <summary>
/// A condition judged only by the process that watches it (the Worker's
/// dashboard check): the episode starts at the first observation in this process.
/// </summary>
public sealed class HealthConditionTracker
{
    private readonly HealthEpisodeKind _kind;
    private readonly string _subject;

    public HealthConditionTracker(HealthEpisodeKind kind, string subject)
    {
        _kind = kind;
        _subject = subject ?? "";
    }

    public HealthEpisode? Open { get; private set; }
    public bool Alerted { get; private set; }

    public HealthConditionStep Observe(bool conditionTrue, DateTime nowUtc, int thresholdMinutes)
    {
        DateTime now = HealthTime.AsUtc(nowUtc);
        if (conditionTrue)
        {
            Open ??= new HealthEpisode(_kind, _subject, now);
            TimeSpan duration = now - Open.StartUtc;
            return !Alerted && duration >= HealthWatchPolicy.Threshold(thresholdMinutes)
                ? new HealthConditionStep(HealthConditionChange.AlertDue, Open, false, duration)
                : new HealthConditionStep(HealthConditionChange.None, Open, Alerted, duration);
        }

        if (Open is null)
            return new HealthConditionStep(HealthConditionChange.None, null, false, TimeSpan.Zero);

        var closed = new HealthConditionStep(HealthConditionChange.Closed, Open, Alerted, now - Open.StartUtc);
        Open = null;
        Alerted = false;
        return closed;
    }

    public void MarkAlerted()
    {
        if (Open is not null)
            Alerted = true;
    }
}

/// <summary>
/// The Web's Worker-stale state across checks. The alert is due when the heartbeat
/// is older than the threshold AND this Web process has seen the condition for
/// min(threshold, 60 s): a Web started after a planned stop of both apps gives the
/// Worker a minute to come back before it alerts.
/// </summary>
public sealed class WorkerStaleWatch
{
    private DateTime _firstObservedUtc;

    public HealthEpisode? Open { get; private set; }
    public bool Alerted { get; private set; }

    public HealthConditionStep Observe(WorkerHealthAssessment assessment, DateTime nowUtc, int thresholdMinutes)
    {
        DateTime now = HealthTime.AsUtc(nowUtc);
        if (assessment.ConditionOpen && assessment.Episode is { } episode)
        {
            if (Open is not null && Open.Key != episode.Key)
            {
                // The Worker came back and went down again between two checks:
                // close the old episode now; the next check opens the new one.
                return Close(now);
            }

            if (Open is null)
            {
                Open = episode;
                Alerted = false;
                _firstObservedUtc = now;
            }

            TimeSpan threshold = HealthWatchPolicy.Threshold(thresholdMinutes);
            bool due = !Alerted && assessment.AlertDue &&
                       now - _firstObservedUtc >= HealthWatchPolicy.ObservationFor(threshold);
            return new HealthConditionStep(
                due ? HealthConditionChange.AlertDue : HealthConditionChange.None, Open, Alerted, now - Open.StartUtc);
        }

        return Open is null
            ? new HealthConditionStep(HealthConditionChange.None, null, false, TimeSpan.Zero)
            : Close(now);
    }

    public void MarkAlerted()
    {
        if (Open is not null)
            Alerted = true;
    }

    private HealthConditionStep Close(DateTime now)
    {
        var closed = new HealthConditionStep(HealthConditionChange.Closed, Open, Alerted, now - Open!.StartUtc);
        Open = null;
        Alerted = false;
        return closed;
    }
}
