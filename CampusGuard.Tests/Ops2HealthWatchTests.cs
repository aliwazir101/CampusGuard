using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Tests;

/// <summary>
/// OPS-2c (D7): the pure health-watch rules. A stale Worker opens one condition and
/// hides the cameras; a camera outage is judged by its last frame; a bare reconnect
/// never ends an outage; episode keys are the same in every process.
/// </summary>
public class Ops2HealthWatchTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);

    private static DeviceHealth Worker(DateTime lastSeen, bool online = true) => new()
    {
        DeviceId = SystemHealthDeviceIds.VisionWorker,
        DeviceType = "Service",
        IsOnline = online,
        LastSeenUtc = lastSeen
    };

    private static DeviceHealth Camera(string name, DateTime lastSeen, bool online, DateTime? lastFrame) => new()
    {
        DeviceId = name,
        DeviceType = "Camera",
        IsOnline = online,
        LastSeenUtc = lastSeen,
        LastFrameUtc = lastFrame
    };

    // ---- Episode keys ------------------------------------------------------------

    [Fact]
    public void EpisodeKey_IsBuiltFromKindSubjectAndWholeUtcSecond()
    {
        var episode = new HealthEpisode(HealthEpisodeKind.CameraOffline, "Main Gate", Now.AddMilliseconds(740));

        Assert.Equal("health:camera-offline:Main Gate:20261205T100000Z", episode.Key);
        Assert.Equal(episode.Key + ":restored", episode.RestoredKey);
        Assert.Equal(HealthAlertRules.CameraOffline, episode.RuleKey);
        Assert.Equal("[" + episode.Key + "]", HealthEpisode.Marker(episode.Key));
    }

    [Fact]
    public void EpisodeKey_IsStableAcrossProcesses_LocalAndUtcOfOneInstantAgree()
    {
        // A restart reads the same instant back (SQLite may return it as Local).
        var fromUtc = new HealthEpisode(HealthEpisodeKind.WorkerStale, HealthWatchPolicy.WorkerSubject, Now);
        var fromLocal = new HealthEpisode(HealthEpisodeKind.WorkerStale, HealthWatchPolicy.WorkerSubject, Now.ToLocalTime());

        Assert.Equal(fromUtc.Key, fromLocal.Key);
        Assert.Equal(fromUtc, fromLocal);
        Assert.Equal(1001, HealthEventIds.Opened(HealthEpisodeKind.WorkerStale));
        Assert.Equal(1102, HealthEventIds.Restored(HealthEpisodeKind.CameraOffline));
        Assert.Equal(1103, HealthEventIds.Restored(HealthEpisodeKind.DashboardUnreachable));
    }

    [Fact]
    public void ThresholdRules_FallBackAndClamp()
    {
        Assert.True(HealthAlertRules.HasThreshold("WorkerStale"));
        Assert.True(HealthAlertRules.HasThreshold("DashboardUnreachable"));
        Assert.True(HealthAlertRules.HasThreshold("CameraOffline"));
        Assert.False(HealthAlertRules.HasThreshold("SpoofAttempt"));
        Assert.Equal(3, HealthAlertRules.EffectiveThresholdMinutes(0, 3));
        Assert.Equal(7, HealthAlertRules.EffectiveThresholdMinutes(7, 3));
        Assert.Equal(1440, HealthAlertRules.EffectiveThresholdMinutes(5000, 3));
        Assert.False(HealthAlertRules.IsValidThreshold(0));
        Assert.False(HealthAlertRules.IsValidThreshold(1441));
        Assert.True(HealthAlertRules.IsValidThreshold(1));
    }

    // ---- Worker stale ------------------------------------------------------------

    [Fact]
    public void Worker_NoRow_IsNotACondition()
    {
        Assert.False(HealthWatchPolicy.AssessWorker(null, Now, 3).ConditionOpen);
    }

    [Fact]
    public void Worker_FreshHeartbeat_IsHealthy()
    {
        var state = HealthWatchPolicy.AssessWorker(Worker(Now.AddSeconds(-20)), Now, 3);

        Assert.False(state.ConditionOpen);
        Assert.Null(state.Episode);
    }

    [Fact]
    public void Worker_StaleHeartbeat_OpensAtTwoMinutes_AndIsDueAtTheThreshold()
    {
        var at100 = HealthWatchPolicy.AssessWorker(Worker(Now.AddSeconds(-100)), Now, 3);
        var at130 = HealthWatchPolicy.AssessWorker(Worker(Now.AddSeconds(-130)), Now, 3);
        var at180 = HealthWatchPolicy.AssessWorker(Worker(Now.AddSeconds(-180)), Now, 3);

        Assert.False(at100.ConditionOpen);
        Assert.True(at130.ConditionOpen);
        Assert.False(at130.AlertDue);
        Assert.True(at180.AlertDue);
        Assert.Equal(Now.AddSeconds(-180), at180.Episode!.StartUtc);
        Assert.Equal(at130.Episode!.Key, HealthWatchPolicy.AssessWorker(Worker(Now.AddSeconds(-130)), Now.AddMinutes(5), 3).Episode!.Key);
    }

    [Fact]
    public void Worker_ReportedStop_OpensAtOnce_ButAlertsOnlyAfterTheThreshold()
    {
        var justStopped = HealthWatchPolicy.AssessWorker(Worker(Now.AddSeconds(-5), online: false), Now, 3);
        var stoppedLong = HealthWatchPolicy.AssessWorker(Worker(Now.AddMinutes(-4), online: false), Now, 3);

        Assert.True(justStopped.ConditionOpen);
        Assert.True(justStopped.ReportedStop);
        Assert.False(justStopped.AlertDue);
        Assert.True(stoppedLong.AlertDue);
    }

    [Fact]
    public void Worker_OneMinuteThreshold_OpensTheBannerAtOneMinute()
    {
        Assert.False(HealthWatchPolicy.AssessWorker(Worker(Now.AddSeconds(-50)), Now, 1).ConditionOpen);
        Assert.True(HealthWatchPolicy.AssessWorker(Worker(Now.AddSeconds(-61)), Now, 1).AlertDue);
    }

    [Fact]
    public void WorkerWatch_AWebStartedLate_GivesTheWorkerAMinute_ThenAlertsOnce_ThenCloses()
    {
        var watch = new WorkerStaleWatch();
        var row = Worker(Now.AddMinutes(-30), online: false);

        var first = watch.Observe(HealthWatchPolicy.AssessWorker(row, Now, 3), Now, 3);
        var later = watch.Observe(HealthWatchPolicy.AssessWorker(row, Now.AddSeconds(61), 3), Now.AddSeconds(61), 3);
        watch.MarkAlerted();
        var again = watch.Observe(HealthWatchPolicy.AssessWorker(row, Now.AddSeconds(90), 3), Now.AddSeconds(90), 3);
        var back = watch.Observe(
            HealthWatchPolicy.AssessWorker(Worker(Now.AddSeconds(100)), Now.AddSeconds(105), 3), Now.AddSeconds(105), 3);

        Assert.Equal(HealthConditionChange.None, first.Change);
        Assert.Equal(HealthConditionChange.AlertDue, later.Change);
        Assert.Equal(HealthConditionChange.None, again.Change);
        Assert.Equal(HealthConditionChange.Closed, back.Change);
        Assert.True(back.WasAlerted);
        Assert.Equal(Now.AddMinutes(-30), back.Episode!.StartUtc);
        Assert.Null(watch.Open);
    }

    // ---- Banner ------------------------------------------------------------------

    [Fact]
    public void Banner_WorkerDown_ShowsOneRedItem_AndNoCameraStorm()
    {
        var tracker = new HealthBannerTracker();
        var rows = new[]
        {
            Worker(Now.AddMinutes(-10)),
            Camera("Main Gate", Now.AddMinutes(-10), false, Now.AddMinutes(-20)),
            Camera("ANPR", Now.AddMinutes(-10), false, Now.AddMinutes(-20))
        };

        var snapshot = tracker.Evaluate(rows[0], new[] { "Main Gate", "ANPR" }, rows, Now, 3, 5);

        var item = Assert.Single(snapshot.Items);
        Assert.Equal(HealthBannerSeverity.Critical, item.Severity);
        Assert.Equal(HealthEpisodeKind.WorkerStale, item.Kind);
        Assert.Equal("Vision Worker not responding", item.Title);
        Assert.Equal(Now.AddMinutes(-10), item.SinceUtc);
    }

    [Fact]
    public void Banner_CameraWithoutFramesBeyondTheThreshold_ShowsAfterTheObservationMinute()
    {
        var tracker = new HealthBannerTracker();
        var worker = Worker(Now.AddSeconds(-10));
        var camera = Camera("Main Gate", Now.AddSeconds(-10), false, Now.AddMinutes(-6));
        string[] enabled = { "Main Gate" };

        var first = tracker.Evaluate(worker, enabled, new[] { worker, camera }, Now, 3, 5);
        var second = tracker.Evaluate(worker, enabled, new[] { worker, camera }, Now.AddSeconds(61), 3, 5);

        Assert.Empty(first.Items);
        var item = Assert.Single(second.Items);
        Assert.Equal(HealthBannerSeverity.Warning, item.Severity);
        Assert.Equal("Main Gate", item.Subject);
        Assert.Equal(Now.AddMinutes(-6), item.SinceUtc);
    }

    [Fact]
    public void Banner_ReconnectedCameraWithoutFrames_StaysOffline_AndAFreshFrameClearsIt()
    {
        var tracker = new HealthBannerTracker();
        var worker = Worker(Now.AddSeconds(-5));
        string[] enabled = { "ANPR" };
        // "Connected" writes an online row, but no frame came for 6 minutes.
        var reconnected = Camera("ANPR", Now.AddSeconds(-5), true, Now.AddMinutes(-6));
        var streaming = Camera("ANPR", Now.AddSeconds(80), true, Now.AddSeconds(80));

        tracker.Evaluate(worker, enabled, new[] { worker, reconnected }, Now, 3, 5);
        var stillDown = tracker.Evaluate(worker, enabled, new[] { worker, reconnected }, Now.AddSeconds(70), 3, 5);
        var cleared = tracker.Evaluate(worker, enabled, new[] { worker, streaming }, Now.AddSeconds(85), 3, 5);

        Assert.Single(stillDown.Items);
        Assert.Empty(cleared.Items);
    }

    [Fact]
    public void Banner_DisabledOrUnknownCameras_AndYoungOutages_DoNotShow()
    {
        var tracker = new HealthBannerTracker();
        var worker = Worker(Now.AddSeconds(-5));
        var disabled = Camera("Office", Now.AddDays(-2), false, Now.AddDays(-2));
        var young = Camera("Main Gate", Now.AddSeconds(-5), false, Now.AddMinutes(-2));

        tracker.Evaluate(worker, new[] { "Main Gate", "Never Started" }, new[] { worker, disabled, young }, Now, 3, 5);
        var later = tracker.Evaluate(worker, new[] { "Main Gate", "Never Started" }, new[] { worker, disabled, young }, Now.AddSeconds(90), 3, 5);

        Assert.Empty(later.Items);
    }

    [Fact]
    public void Banner_CameraWithNoRecordedFrame_CountsFromTheFirstObservation()
    {
        var tracker = new HealthBannerTracker();
        var worker = Worker(Now.AddSeconds(-5));
        var camera = Camera("Main Gate", Now.AddSeconds(-5), false, null);

        tracker.Evaluate(worker, new[] { "Main Gate" }, new[] { worker, camera }, Now, 3, 1);
        var atThreshold = tracker.Evaluate(worker, new[] { "Main Gate" }, new[] { worker, camera }, Now.AddSeconds(60), 3, 1);

        var item = Assert.Single(atThreshold.Items);
        Assert.Equal(Now, item.SinceUtc);
        Assert.Equal("No frame received yet.", item.Detail);
    }

    [Fact]
    public void Banner_ScopedUsersSeeTheWorkerAndTheirCameras_UnknownScopeOnlyTheWorker()
    {
        var items = new[]
        {
            new HealthBannerItem(HealthBannerSeverity.Critical, HealthEpisodeKind.WorkerStale, "vision-worker", "w", "", Now),
            new HealthBannerItem(HealthBannerSeverity.Warning, HealthEpisodeKind.CameraOffline, "Main Gate", "a", "", Now),
            new HealthBannerItem(HealthBannerSeverity.Warning, HealthEpisodeKind.CameraOffline, "ANPR", "b", "", Now)
        };
        var snapshot = new HealthBannerSnapshot(Now, WorkerHealthAssessment.NoHeartbeat, items);
        var operatorScope = new UserScope(false, new[] { "main gate" }, Array.Empty<int>());

        Assert.Equal(3, snapshot.VisibleTo(UserScope.Unscoped).Count);
        Assert.Equal(new[] { "vision-worker", "Main Gate" }, snapshot.VisibleTo(operatorScope).Select(i => i.Subject));
        Assert.Equal(new[] { "vision-worker" }, snapshot.VisibleTo(UserScope.Empty).Select(i => i.Subject));
        Assert.Equal(new[] { "vision-worker" }, snapshot.VisibleTo(null).Select(i => i.Subject));
    }

    // ---- Camera outage clock -----------------------------------------------------

    [Fact]
    public void OutageClock_StartsAtTheLastFrame_AndABareReconnectDoesNotResetIt()
    {
        var clock = new CameraOutageClock("Main Gate", null);
        clock.ObserveFrame(Now);

        var opened = clock.ObserveOffline(Now.AddSeconds(10));        // connection failed
        // A reconnect calls nothing; the next failure (stream stopped) keeps the start.
        var again = clock.ObserveOffline(Now.AddMinutes(3));

        Assert.Equal(Now, opened.StartUtc);
        Assert.Same(opened, again);
        Assert.False(clock.IsAlertDue(Now.AddMinutes(4), 5));
        Assert.True(clock.IsAlertDue(Now.AddMinutes(5), 5));
    }

    [Fact]
    public void OutageClock_AllPathsShareOneEpisode_AndOnlyAFrameEndsIt()
    {
        var clock = new CameraOutageClock("ANPR", Now.AddMinutes(-1));

        var stalled = clock.ObserveOffline(Now);
        var failed = clock.ObserveOffline(Now.AddSeconds(30));
        var stopped = clock.ObserveOffline(Now.AddSeconds(60));
        clock.MarkAlerted();
        var end = clock.ObserveFrame(Now.AddMinutes(7));

        Assert.Same(stalled, failed);
        Assert.Same(stalled, stopped);
        Assert.NotNull(end);
        Assert.True(end!.AlertedHere);
        Assert.Equal(TimeSpan.FromMinutes(8), end.Duration);
        Assert.Null(clock.Outage);
        Assert.Null(clock.ObserveFrame(Now.AddMinutes(8)));
    }

    [Fact]
    public void OutageClock_AfterAWorkerRestart_KeepsThePersistedStart_ButObservesAMinuteFirst()
    {
        // The camera died 30 minutes ago; the Worker restarted just now.
        var clock = new CameraOutageClock("Main Gate", Now.AddMinutes(-30).ToLocalTime());

        var episode = clock.ObserveOffline(Now);

        Assert.Equal(Now.AddMinutes(-30), episode.StartUtc);
        Assert.False(clock.IsAlertDue(Now.AddSeconds(30), 5));
        Assert.True(clock.IsAlertDue(Now.AddSeconds(60), 5));
    }

    [Fact]
    public void OutageClock_WithoutAnyFrame_StartsAtTheFirstOfflineObservation()
    {
        var clock = new CameraOutageClock("New Camera", null);

        var episode = clock.ObserveOffline(Now);
        clock.MarkAlerted();

        Assert.Equal(Now, episode.StartUtc);
        Assert.False(clock.IsAlertDue(Now.AddMinutes(10), 5));
        Assert.Null(clock.LastFrameUtc);
    }

    // ---- Dashboard condition -----------------------------------------------------

    [Fact]
    public void ConditionTracker_StartsAtTheFirstFailure_AlertsOnce_ThenRestores()
    {
        var tracker = new HealthConditionTracker(HealthEpisodeKind.DashboardUnreachable, HealthWatchPolicy.DashboardSubject);

        var first = tracker.Observe(true, Now, 5);
        var due = tracker.Observe(true, Now.AddMinutes(5), 5);
        tracker.MarkAlerted();
        var quiet = tracker.Observe(true, Now.AddMinutes(6), 5);
        var closed = tracker.Observe(false, Now.AddMinutes(7), 5);
        var idle = tracker.Observe(false, Now.AddMinutes(8), 5);

        Assert.Equal(HealthConditionChange.None, first.Change);
        Assert.Equal(HealthConditionChange.AlertDue, due.Change);
        Assert.Equal("health:dashboard-unreachable:dashboard:20261205T100000Z", due.Episode!.Key);
        Assert.Equal(HealthConditionChange.None, quiet.Change);
        Assert.Equal(HealthConditionChange.Closed, closed.Change);
        Assert.True(closed.WasAlerted);
        Assert.Equal(TimeSpan.FromMinutes(7), closed.Duration);
        Assert.Equal(HealthConditionChange.None, idle.Change);
    }

    // ---- Source contracts --------------------------------------------------------

    [Fact]
    public void CameraWorker_ObservesTheOutageOnAllThreeOfflinePaths_AndEndsItOnlyOnAFrame()
    {
        string source = File.ReadAllText(SourceFile("CampusGuard.VisionWorker", "HostedServices", "CameraWorker.cs"));

        Assert.Equal(3, Count(source, "ObserveCameraOutage(cam, outage);"));
        Assert.Equal(1, Count(source, "outage.ObserveFrame(frameUtc)"));
        foreach (string path in new[] { "\"Capture stalled\"", "\"Connection failed\"", "\"Frame stream stopped\"" })
        {
            int at = source.IndexOf(path, StringComparison.Ordinal);
            Assert.True(at > 0, path);
            Assert.True(source.IndexOf("ObserveCameraOutage(cam, outage);", at, StringComparison.Ordinal) - at < 400, path);
        }
        Assert.DoesNotContain("downSinceUtc", source);
    }

    [Fact]
    public void MainLayout_ShowsTheHealthBanner_BetweenTheHeaderAndTheWorkspace()
    {
        string layout = File.ReadAllText(SourceFile("CampusGuard.Web", "Components", "Layout", "MainLayout.razor"));

        int header = layout.IndexOf("</header>", StringComparison.Ordinal);
        int banner = layout.IndexOf("<HealthBanner />", StringComparison.Ordinal);
        int workspace = layout.IndexOf("<div class=\"workspace-wrapper\">", StringComparison.Ordinal);
        Assert.True(header > 0 && banner > header && workspace > banner);
        Assert.Contains("<Authorized>", layout[header..banner]);
    }

    private static int Count(string text, string value)
    {
        int count = 0;
        for (int at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    private static string SourceFile(params string[] parts)
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "CampusGuard.slnx")))
            current = current.Parent;
        Assert.NotNull(current);
        return Path.Combine(new[] { current!.FullName }.Concat(parts).ToArray());
    }
}
