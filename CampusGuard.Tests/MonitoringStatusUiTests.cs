using System.Reflection;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Core.Application.AccessEvents.Queries;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Web.Components.Layout;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    private const BindingFlags MonitoringPrivate = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public void P8_ShellCannotClaimConnectedMonitoringFromDatabaseAvailabilityAlone()
    {
        using var f = new Fixture(); using var db = RecoveryDatabase(Path.Combine(f.Root, "p8-empty.db"));
        var layout = new MainLayout();
        typeof(MainLayout).GetProperty("Database", MonitoringPrivate)!.SetValue(layout, db);
        typeof(MainLayout).GetMethod("RefreshMonitoringStatus", MonitoringPrivate)?.Invoke(layout, null);
        string label = (string)typeof(MainLayout).GetProperty("SystemStatusLabel", MonitoringPrivate)!.GetValue(layout)!;
        Assert.Equal("No cameras yet", label);   // UI P1 words (UI-PLAN 5.3)
    }

    // Render the production page's markup without starting its polling/SignalR
    // lifecycle. All data is disposable; no host, UI application or listener runs.
    public sealed class EntryExitMarkupProbe : ComponentBase
    {
        [Parameter] public IFaceDatabase Database { get; set; } = null!;
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            var page = new EntryExit();
            typeof(EntryExit).GetProperty("Database", MonitoringPrivate)?.SetValue(page, Database);
            typeof(EntryExit).GetField("_ctx", MonitoringPrivate)!.SetValue(page, new CurrentUserContext("test", "Admin", UserScope.Unscoped));
            typeof(EntryExit).GetMethod("RefreshMonitoringStatus", MonitoringPrivate)?.Invoke(page, null);
            typeof(EntryExit).GetMethod("BuildRenderTree", MonitoringPrivate)!.Invoke(page, new object[] { builder });
        }
    }

    [Fact]
    public async Task P8_ZeroAccessPointsRenderNoConfiguredMonitoringInsteadOfAllClear()
    {
        using var f = new Fixture(); using var db = RecoveryDatabase(Path.Combine(f.Root, "p8-markup.db"));
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        string html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<EntryExitMarkupProbe>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { [nameof(EntryExitMarkupProbe.Database)] = db }))).ToHtmlString());
        Assert.DoesNotContain("All clear", html);
        Assert.Contains("No access points configured", html);
        Assert.Contains("formal", html); // no camera sighting becomes an access transaction
    }
    [Theory]
    // UI P1 (UI-PLAN 5.3): the same states in plain words; the camera part is the shared camera
    // state, so a camera that never sent a picture while the Worker reports is "waiting".
    [InlineData("disabled", "All cameras turned off")]
    [InlineData("worker-missing", "Status not known")]
    [InlineData("worker-offline", "Cameras are not being watched")]
    [InlineData("worker-stale", "Cameras are not being watched")]
    [InlineData("gallery-missing", "Recognition state not known")]
    [InlineData("gallery-failed", "Recognition not ready")]
    [InlineData("restart", "Recognition needs a restart")]
    [InlineData("coverage", "Some face photos not loaded")]
    [InlineData("recognition-disabled", "Face recognition turned off")]
    [InlineData("gallery-empty", "No people enrolled yet")]
    [InlineData("camera-missing", "1 camera waiting")]
    [InlineData("camera-offline", "1 camera waiting")]
    [InlineData("camera-stale", "1 camera waiting")]
    [InlineData("inference", "Recognition not ready")]
    [InlineData("recognition-stale", "Recognition not ready")]
    [InlineData("active", "1 camera online")]
    [InlineData("alerts", "1 camera online")]
    public async Task P8_StatusUsesDisposableSqliteConfigurationAndFreshProducerReports(string state, string expected)
    {
        using var f = new Fixture(); using var db = RecoveryDatabase(Path.Combine(f.Root, "p8-status.db"));
        int camera = db.SaveCamera(new CameraDevice { Name = "P8 camera", Enabled = state != "disabled", Purpose = "Face", OperationalPurpose = CameraOperationalPurpose.FaceAccess });
        void Health(string id, bool online = true, string details = "Ready: operational", int age = 0) => db.SaveDeviceHealth(new DeviceHealth {
            DeviceId = id, DeviceType = id.StartsWith("__") ? "Service" : "Camera", IsOnline = online, Details = details, LastSeenUtc = T0.AddSeconds(-age) });
        if (state != "worker-missing") Health(SystemHealthDeviceIds.VisionWorker, state != "worker-offline", age: state == "worker-stale" ? 121 : 0);
        if (state != "camera-missing") Health("P8 camera", state != "camera-offline", age: state == "camera-stale" ? 181 : 0);
        if (state != "gallery-missing") Health(SystemHealthDeviceIds.RecognitionGallery, state != "gallery-failed", state switch {
            "restart" => "Restart required: sensitive-test-sentinel", "coverage" => "Degraded: sensitive-test-sentinel",
            "recognition-disabled" => "Disabled: configuration", "gallery-empty" => "Empty: no identities", _ => "Ready: available" });
        Health($"__recognition:camera:{camera}__", state != "inference", age: state == "recognition-stale" ? 121 : 0);
        if (state == "alerts") db.SaveAlert(new Alert { AlertSource = "P8 camera", Message = "Isolated observation", TimestampUtc = T0 });
        var status = MonitoringStatusPolicy.Read(db, T0);
        Assert.Equal(expected, status.Label); Assert.DoesNotContain("sensitive-test-sentinel", status.Detail);
        Assert.Equal(state is "active" or "alerts", status.Level == HealthLevel.Healthy);
        if (state == "active") Assert.Contains("no unacknowledged alerts", status.Detail);
        if (state == "alerts") Assert.Contains("Open Alerts", status.Detail);
        // Read-only presentation cannot generate observations or access authority.
        Assert.Empty(db.GetRecentAccessLogs(100));
        var stats = await new GetEntryExitStatsQueryHandler(db).Handle(new(), default);
        Assert.Equal(0, stats.CurrentlyInside); Assert.False(stats.InsideIsAvailable);
    }

    [Fact]
    public async Task P8_ConfiguredAccessPointsWithoutHealthAreCountedAsUnknownAndRemainScoped()
    {
        using var f = new Fixture(); using var db = RecoveryDatabase(Path.Combine(f.Root, "p8-points.db"));
        db.SaveCamera(new CameraDevice { Name = "Assigned camera", Enabled = true, Purpose = "Face", OperationalPurpose = CameraOperationalPurpose.FaceAccess });
        db.SaveCamera(new CameraDevice { Name = "Other camera", Enabled = false, Purpose = "Plate" });
        var stats = await new GetEntryExitStatsQueryHandler(db).Handle(new(), default);
        Assert.Equal(2, stats.AccessPoints.Count);
        Assert.Equal("Unknown", stats.AccessPoints.Single(p => p.Name == "Assigned camera").State);
        Assert.Equal("Disabled", stats.AccessPoints.Single(p => p.Name == "Other camera").State);
        var scope = new UserScope(false, new[] { "Assigned camera" }, Array.Empty<int>());
        var scoped = await new GetEntryExitStatsQueryHandler(db).Handle(new(scope), default);
        Assert.Equal("Assigned camera", Assert.Single(scoped.AccessPoints).Name);
        Assert.Equal("No access points in your scope", MonitoringStatusPolicy.Read(db, T0, UserScope.Empty, true).Label);
    }

    [Fact]
    public void P8_StorageFailureCannotLeakExceptionDetailsOrInventHealthyMonitoring()
    {
        using var f = new Fixture(); var proxy = DispatchProxy.Create<IFaceDatabase, FaultDatabase>();
        var fault = (FaultDatabase)(object)proxy; fault.Inner = f.Db; fault.Available = false;
        Assert.Equal("Records not available", MonitoringStatusPolicy.Read(proxy, T0).Label);
        fault.Available = true; fault.FailMethod = "GetCameras";
        var verdict = MonitoringStatusPolicy.Read(proxy, T0);
        Assert.Equal("Status not known", verdict.Label); Assert.Equal(HealthLevel.Unknown, verdict.Level);
        Assert.DoesNotContain("sensitive-test-sentinel", verdict.Detail);
    }

}
