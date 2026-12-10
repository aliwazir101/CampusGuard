using System.Text.RegularExpressions;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Dashboard;
using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Navigation;

namespace CampusGuard.Tests;

/// <summary>
/// UI-4b: the polish before the mall trial. One test region per fix of the
/// brief: the "Latest records" tab, the banner's camera names, one recognition
/// state for Overview and Live (and the top bar agreeing with it).
/// </summary>
public class Ui4bPolishTests
{
    private const string GateA = Ui4PageHost.GateA;
    private const string GateB = Ui4PageHost.GateB;         // "Gate B [Group: Hostels | Side: North]"

    // ====================================================================
    // 1. One "Live" in the menu: All activity's first tab is "Latest records"
    // ====================================================================

    [Theory]
    [InlineData(AccessControl.Admin)]
    [InlineData(AccessControl.Operator)]
    [InlineData(AccessControl.Viewer)]
    public void ThePalette_StillFindsLatestRecords_ByTheOldNameLiveView(string role)
    {
        var commands = NavigationModel.Commands(role, supportTools: true);

        var found = Assert.Single(NavigationModel.FindCommands(commands, "live view"));
        Assert.Equal("/activity", found.Href);
        Assert.Equal("Go to All activity \u203a Latest records", found.Title);
        Assert.Equal("Daily work \u00b7 was Live view", found.Detail);

        // "live" alone offers the Live page first; Latest records is still among the answers.
        var live = NavigationModel.FindCommands(commands, "live");
        Assert.Equal("/live", live[0].Href);
        Assert.Contains(live, c => c.Href == "/activity");
    }

    [Fact]
    public void OnlyTheLivePage_IsCalledLive_InTheMenuAndTheTabs()
    {
        var labels = NavigationModel.Groups
            .SelectMany(group => group.Items)
            .SelectMany(item => item.Tabs.Select(tab => (Item: item.Label, Tab: tab.Label, tab.Route)))
            .ToList();

        Assert.All(labels.Where(entry => entry.Route != NavigationModel.LiveRoute), entry =>
        {
            Assert.DoesNotContain("Live", entry.Item, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Live", entry.Tab, StringComparison.OrdinalIgnoreCase);
        });
        Assert.Contains(labels, entry => entry is { Item: "All activity", Tab: "Latest records", Route: "/activity" });
        Assert.Contains(labels, entry => entry is { Item: "Live", Tab: "Live", Route: "/live" });
    }

    // ====================================================================
    // 2. The health banner names a camera as every page does
    // ====================================================================

    [Fact]
    public void TheBanner_NamesACameraWithoutItsGroup_AndKeepsTheStoredNameForScope()
    {
        var now = new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);
        var worker = new DeviceHealth
        {
            DeviceId = SystemHealthDeviceIds.VisionWorker, DeviceType = "Service", IsOnline = true, LastSeenUtc = now.AddSeconds(-10)
        };
        var camera = new DeviceHealth
        {
            DeviceId = GateB, DeviceType = "Camera", IsOnline = false, LastSeenUtc = now.AddSeconds(-10), LastFrameUtc = now.AddMinutes(-6)
        };
        var tracker = new HealthBannerTracker();
        string[] enabled = [GateB];

        tracker.Evaluate(worker, enabled, [worker, camera], now, 3, 5);
        var item = Assert.Single(tracker.Evaluate(worker, enabled, [worker, camera], now.AddSeconds(61), 3, 5).Items);

        Assert.Equal("Camera Gate B offline", item.Title);
        Assert.DoesNotContain("[", item.Title);
        Assert.Equal(GateB, item.Subject);                  // scope and episode keys still use the stored name

        var snapshot = new HealthBannerSnapshot(now, HealthWatchPolicy.AssessWorker(worker, now, 3), [item]);
        Assert.Single(snapshot.VisibleTo(new UserScope(false, [GateB], [], "operator1")));
        Assert.Empty(snapshot.VisibleTo(new UserScope(false, [GateA], [], "operator2")));
    }

    // ====================================================================
    // 3. One recognition state: Overview's card, Live's footer, the top bar
    // ====================================================================

    public enum RecognitionCase { Running, NotKnown, Down }

    [Theory]
    [InlineData(RecognitionCase.Running, "Running", HealthLevel.Healthy, "Monitoring active")]
    [InlineData(RecognitionCase.NotKnown, "State not known", HealthLevel.Warning, "Recognition unavailable")]
    [InlineData(RecognitionCase.Down, "Not running", HealthLevel.Critical, "Monitoring worker unavailable")]
    public async Task OverviewLiveAndTheTopBar_AgreeOnRecognition(
        RecognitionCase state, string value, HealthLevel level, string topBar)
    {
        using var t = new Ui4PageHost(AccessControl.Admin, address: "http://localhost/");
        int gateA = t.Camera(GateA);
        t.CameraHealth(GateA);

        DateTime seen = state == RecognitionCase.Down ? DateTime.UtcNow.AddMinutes(-10) : DateTime.UtcNow;
        t.Db.SaveDeviceHealth(new DeviceHealth
        {
            DeviceId = SystemHealthDeviceIds.VisionWorker, DeviceType = "Service", IsOnline = true, LastSeenUtc = seen
        });
        if (state != RecognitionCase.NotKnown)
        {
            // What the Worker publishes once recognition is up: the gallery and each face camera.
            foreach (string id in new[] { SystemHealthDeviceIds.RecognitionGallery, $"__recognition:camera:{gateA}__" })
                t.Db.SaveDeviceHealth(new DeviceHealth
                {
                    DeviceId = id, DeviceType = "Recognition", IsOnline = true, LastSeenUtc = seen, Details = "Ready: 3 identities."
                });
        }

        // The rule both pages read.
        var health = await t.Mediator.Send(new GetServiceHealthQuery());
        var recognition = RecognitionState.Of(health.Worker!, health.Recognition);
        Assert.Equal(value, recognition.Value);
        Assert.Equal(level, recognition.Level);

        // Overview's card and Live's footer say the same thing.
        var card = HealthCards.Build(health, null, 0, DateTime.Now).Single(c => c.Key == HealthCards.RecognitionKey);
        Assert.Equal((value, level), (card.Value, card.Level));
        Assert.Equal("Recognition service: " + value.ToLowerInvariant(), LiveView.HealthFacts(health, false, 10)[0]);

        string overview = await t.RenderAsync<Overview>();
        Assert.Matches($@"<span class=""ov-check-what""[^>]*>Recognition</span>[\s\S]*?<span class=""ov-check-value""[^>]*>{value}</span>", overview);
        string live = await t.RenderAsync<Live>();
        Assert.Matches($@"<span[^>]*>Recognition service: {value.ToLowerInvariant()}</span>", live);

        // The top bar keeps its own policy; in the same state it agrees in words and in tone.
        var pill = MonitoringStatusPolicy.Read(t.Db, DateTime.UtcNow);
        Assert.Equal(topBar, pill.Label);
        Assert.Equal(TopBarTone(level), TopBarTone(pill.Level));
        Assert.Contains(topBar, live);                       // Live's own status badge reads the same policy
    }

    [Fact]
    public void OverviewAndLive_ReadTheOneRecognitionRule()
    {
        string board = Ui4PageHost.Source("CampusGuard.Core", "Application", "Dashboard", "OverviewBoard.cs");
        string live = Ui4PageHost.Source("CampusGuard.Web", "Components", "Pages", "LiveView.cs");

        Assert.Contains("RecognitionState.Of(worker, recognition)", board);
        Assert.Contains("RecognitionState.Of(health.Worker, health.Recognition)", live);
        // Neither keeps words of its own for the state.
        Assert.DoesNotContain("\"State not known\"", board);
        Assert.DoesNotContain("\"running\"", live);
        Assert.DoesNotContain("\"not running\"", live);
    }

    /// <summary>The top bar's three colours (MainLayout: is-ok, is-fault, is-check).</summary>
    private static string TopBarTone(HealthLevel level) => level switch
    {
        HealthLevel.Healthy => "is-ok",
        HealthLevel.Critical => "is-fault",
        _ => "is-check"
    };
}
