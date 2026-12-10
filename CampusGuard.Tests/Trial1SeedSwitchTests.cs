using System.Collections.Concurrent;
using System.Reflection;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Infrastructure.AI;
using CampusGuard.Infrastructure.Notifications;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.VisionWorker.Clips;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Diagnostics;
using CampusGuard.VisionWorker.HostedServices;
using CampusGuard.VisionWorker.Pipeline;
using CampusGuard.VisionWorker.Plates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CampusGuard.Tests;

/// <summary>
/// TRIAL-1: CameraSettings:SeedCameraTable. True (the default) seeds an empty
/// Cameras table exactly as before, from MultiCamera:Cameras or else the legacy
/// single camera. False seeds nothing, the Worker idles without errors, and a
/// camera added to the table later (the dashboard's Cameras page writes the same
/// table) is picked up by the running Worker without a restart. Every camera here
/// is disabled with a source that is not a device: nothing is opened.
/// </summary>
public sealed class Trial1SeedSwitchTests
{
    private const string NoDevice = "trial1-test-no-camera";
    private static readonly BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    [Fact]
    public void SeedOn_ByDefault()
    {
        Assert.True(new CameraSettings().SeedCameraTable);
    }

    [Fact]
    public void SeedOn_SeedsTheMultiCameraList_AsBefore()
    {
        using var fixture = new Fixture(
            new CameraSettings { Name = "Legacy camera", Source = NoDevice, Enabled = false },
            new MultiCameraSettings
            {
                Cameras =
                {
                    new CameraConfig { Name = "Seed A", Source = NoDevice, Enabled = false, Direction = "Entry", Purpose = "Face" },
                    new CameraConfig { Name = "Seed B", Source = NoDevice, Enabled = false, Direction = "Exit", Purpose = "Plate" }
                }
            });

        var resolved = fixture.Resolve();

        var stored = fixture.Db.GetCameras().OrderBy(c => c.Name).ToList();
        Assert.Equal(new[] { "Seed A", "Seed B" }, stored.Select(c => c.Name));
        Assert.All(stored, c => Assert.Equal(NoDevice, c.Source));
        Assert.All(stored, c => Assert.False(c.Enabled));
        Assert.Equal(new[] { "Entry", "Exit" }, stored.Select(c => c.Direction));
        Assert.Equal(new[] { "Face", "Plate" }, stored.Select(c => c.Purpose));
        Assert.Equal(new[] { "Seed A", "Seed B" }, resolved.Select(c => c.Name).OrderBy(n => n));
        Assert.Contains(fixture.Logger.Messages, m => m.Contains("seeding the database from appsettings"));
    }

    [Fact]
    public void SeedOn_WithAnEmptyList_SeedsTheLegacySingleCamera_AsBefore()
    {
        using var fixture = new Fixture(
            new CameraSettings { Name = "Legacy camera", Source = NoDevice, Enabled = false, ShowPreview = false },
            new MultiCameraSettings());

        fixture.Resolve();

        var camera = Assert.Single(fixture.Db.GetCameras());
        Assert.Equal("Legacy camera", camera.Name);
        Assert.Equal(NoDevice, camera.Source);
        Assert.False(camera.Enabled);
        Assert.Equal("Entry", camera.Direction);
        Assert.Contains(fixture.Logger.Messages, m => m.Contains("Single-camera mode"));
    }

    [Fact]
    public void SeedOff_SeedsNeitherTheListNorTheLegacyCamera()
    {
        using var fixture = new Fixture(
            new CameraSettings { Name = "Legacy camera", Source = NoDevice, Enabled = false, SeedCameraTable = false },
            new MultiCameraSettings { Cameras = { new CameraConfig { Name = "Seed A", Source = NoDevice, Enabled = false } } });

        Assert.Empty(fixture.Resolve());
        Assert.Empty(fixture.Resolve());

        Assert.Empty(fixture.Db.GetCameras());
        Assert.Contains(fixture.Logger.Messages, m => m.Contains("Camera seeding is off"));
        Assert.DoesNotContain(fixture.Logger.Messages, m => m.Contains("seeding the database"));
    }

    [Fact]
    public void SeedOff_EmptyList_LegacyCameraNotSeededEither()
    {
        using var fixture = new Fixture(
            new CameraSettings { Name = "Legacy camera", Source = NoDevice, Enabled = false, SeedCameraTable = false },
            new MultiCameraSettings());

        Assert.Empty(fixture.Resolve());
        Assert.Empty(fixture.Db.GetCameras());
        Assert.DoesNotContain(fixture.Logger.Messages, m => m.Contains("Single-camera mode"));
    }

    [Fact]
    public async Task SeedOff_WorkerStarts_IdlesWithoutErrors_AndPicksUpALaterCamera_WithoutARestart()
    {
        using var fixture = new Fixture(
            new CameraSettings { Name = "Legacy camera", Source = NoDevice, Enabled = false, SeedCameraTable = false },
            new MultiCameraSettings { Cameras = { new CameraConfig { Name = "Seed A", Source = NoDevice, Enabled = false } } });

        using var stop = new CancellationTokenSource();
        await fixture.Worker.StartAsync(stop.Token);
        try
        {
            Assert.True(TestWaits.Until(() => fixture.Logger.Messages.Any(m => m.Contains("No enabled cameras in the registry"))),
                "The Worker did not finish its first camera-registry pass.");
            Assert.Empty(fixture.Db.GetCameras());

            // What the dashboard's Cameras page does: a row in the same table.
            fixture.Db.SaveCamera(new CameraDevice { Name = "Added later", Source = NoDevice, Enabled = false, Direction = "Entry", Purpose = "Face" });

            // The 3-second registry refresh of the RUNNING Worker reads it.
            Assert.True(TestWaits.Until(() => fixture.Db.GetDeviceHealths().Any(h =>
                    h.DeviceId == "Added later" && h.Details == "Disabled in camera registry")),
                "The running Worker did not pick up the camera added to the table.");
            Assert.False(fixture.Worker.ExecuteTask!.IsCompleted, "The Worker stopped while idling.");
        }
        finally
        {
            stop.Cancel();
            await fixture.Worker.StopAsync(CancellationToken.None);
        }

        Assert.True(fixture.Worker.ExecuteTask!.IsCompletedSuccessfully);
        Assert.Equal(new[] { "Added later" }, fixture.Db.GetCameras().Select(c => c.Name));
        Assert.DoesNotContain(fixture.Logger.Entries, e => e.Level >= LogLevel.Error);
        Assert.DoesNotContain(fixture.Logger.Messages, m => m.Contains("seeding the database"));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = TestTempRoot.NewDirectory("trial1-seed");
        private readonly ServiceProvider _services;

        public SqliteFaceDatabase Db { get; }
        public RecordingLogger Logger { get; } = new();
        public CameraWorker Worker { get; }

        public Fixture(CameraSettings camera, MultiCameraSettings multi)
        {
            Db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, Path.Combine(_root, "Data", "facerec.db"));
            Assert.Empty(Db.GetCameras());

            _services = new ServiceCollection()
                .AddSingleton<IFaceDetector, MockFaceDetector>()
                .AddSingleton<IFaceAligner, MockFaceAligner>()
                .BuildServiceProvider();

            var recognition = Options.Create(new RecognitionSettings
            {
                Enabled = false, ClipsEnabled = false, LivenessEnabled = false, AnprPaddleShadowWriteAudit = false,
                DatabasePath = Path.Combine(_root, "Data", "facerec.db")
            });
            camera.ShowPreview = false;
            Worker = new CameraWorker(Logger, _services, new NeverMediator(),
                Db, new MockFaceEmbedder(), new MockFaceGallery(Db),
                new RecognitionStabilizer(recognition),
                new ClipService(NullLogger<ClipService>.Instance, recognition),
                new PlateWatchlistService(NullLogger<PlateWatchlistService>.Instance, recognition, Db),
                new AnprShadowAuditWriter(recognition, NullLogger<AnprShadowAuditWriter>.Instance),
                Options.Create(camera), Options.Create(multi), recognition,
                new LiveEventBroadcaster(NullLogger<LiveEventBroadcaster>.Instance, Options.Create(new BroadcastSettings())),
                new AlertNotificationService(NullLogger<AlertNotificationService>.Instance, Db, new NeverNotification(), Options.Create(new AlertSettings())),
                new MockLivenessDetector());
        }

        public List<CameraConfig> Resolve() =>
            (List<CameraConfig>)typeof(CameraWorker).GetMethod("ResolveCameras", Private)!.Invoke(Worker, new object[] { true })!;

        public void Dispose()
        {
            Worker.Dispose();
            _services.Dispose();
            Db.Dispose();
            TestTempRoot.TryDelete(_root);
        }
    }

    internal sealed class RecordingLogger : ILogger<CameraWorker>
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();
        public IEnumerable<string> Messages => Entries.Select(e => e.Message);
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Enqueue((level, formatter(state, exception) + exception));
    }

    private sealed class NeverMediator : IMediator
    {
        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Seed tests must not persist events or actuate.");
    }

    private sealed class NeverNotification : INotificationChannel
    {
        public string Name => "Disabled test transport";
        public bool IsConfigured => false;
        public Task<(bool Success, string? Error)> SendAsync(string recipients, string subject, string body) =>
            throw new InvalidOperationException("Seed tests must not send notifications.");
    }
}
