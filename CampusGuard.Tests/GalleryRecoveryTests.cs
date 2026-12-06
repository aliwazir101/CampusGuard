using System.Reflection;
using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Core.Configuration;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.AI;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.VisionWorker.HostedServices;
using CampusGuard.VisionWorker.Pipeline;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CampusGuard.Tests;

public sealed partial class RecognitionFailureTests
{
    [Fact]
    public void P21_BadPhotoCannotDisableOtherTemplates()
    {
        using var f = new Fixture();
        var gallery = FaultIsolationGallery(f, goodPhoto: true);
        gallery.Load();
        Assert.Equal(f.PersonId, gallery.Match(Vector()).PersonId);
        Assert.Equal("Degraded", gallery.LoadState.ToString());
    }

    [Fact]
    public void P21_AllBadPhotosExposeCoverageGap()
    {
        using var f = new Fixture();
        var gallery = FaultIsolationGallery(f, goodPhoto: false);
        gallery.Load();
        Assert.Equal("Degraded", gallery.LoadState.ToString());
        Assert.Equal(0, gallery.TemplateCount);
    }

    [Fact]
    public void P21_HealthInitializedWithoutVisibleFace()
    {
        using var f = new Fixture();
        f.Gallery.ThrowLoad = true;
        f.LoadGallery();
        Assert.Contains(f.Db.GetDeviceHealths(), h => h.DeviceId == "__recognition:gallery__" && !h.IsOnline);
    }

    [Fact]
    public async Task P21_FlappingDoesNotWriteHealthPerFrame()
    {
        using var f = new Fixture();
        var db = DispatchProxy.Create<IFaceDatabase, CountingHealthDatabase>();
        var proxy = (CountingHealthDatabase)(object)db;
        proxy.Inner = f.Db;
        typeof(CameraWorker).GetField("_database", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(f.Worker, db);
        for (int i = 1; i <= 20; i++)
        {
            f.Embedder.Mode = i % 2 == 0 ? "healthy" : "null";
            await f.Process(i, T0.AddMilliseconds(i));
        }
        Assert.Equal(1, proxy.HealthWrites);
        Assert.Equal(2, f.HealthAlerts().Count());
    }

    [Fact]
    public async Task P21_DashboardIncludesRecognitionFailureInOverallHealth()
    {
        using var f = new Fixture();
        foreach (string id in new[] { SystemHealthDeviceIds.WebApplication, SystemHealthDeviceIds.VisionWorker,
                     SystemHealthDeviceIds.EventHub, Camera })
            f.Db.SaveDeviceHealth(new DeviceHealth { DeviceId = id, IsOnline = true, LastSeenUtc = DateTime.UtcNow });
        f.Db.SaveDeviceHealth(new DeviceHealth { DeviceId = "__recognition:gallery__", IsOnline = false,
            LastSeenUtc = DateTime.UtcNow, Details = "Unavailable: database failure; retry pending" });
        var page = new CampusGuard.Web.Components.Pages.SystemHealth();
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        page.GetType().GetProperty("Database", flags)!.SetValue(page, f.Db);
        await (Task)page.GetType().GetMethod("RefreshAsync", flags)!.Invoke(page, null)!;
        Assert.Equal(HealthLevel.Critical, page.GetType().GetField("_overallLevel", flags)!.GetValue(page));
        await page.DisposeAsync();
    }

    [Fact]
    public async Task P21_CoverageGapNowProducesReviewAndRequiresFreshRecovery()
    {
        using var f = new Fixture();
        var gallery = FaultIsolationGallery(f, goodPhoto: false);
        f.UseGallery(gallery); f.LoadGallery();
        Assert.Contains(f.PersonId, gallery.Health.UncoveredPersonIds!);
        await f.Process(1, T0); await f.Process(2, T0.AddSeconds(1));
        // P2.2 supersedes P2.1 suppression: preserve unverified monitoring.
        AssertReview(Assert.Single(f.Mediator.Commands));
        Assert.Contains(f.Db.GetRecentAlerts(1000), a => a.AccessLogId.HasValue && a.Message.Contains("unverified"));
        Assert.NotEmpty(Directory.GetFiles(f.Root, "review_*.jpg", SearchOption.AllDirectories));
        File.WriteAllBytes(Path.Combine(f.EnrollRoot, $"person-{f.PersonId:D8}", "good.jpg"), new byte[] { 1 });
        f.LoadGallery();
        Assert.Equal(GalleryLoadState.Degraded, gallery.LoadState);
        Assert.False(gallery.Health.HasCoverageGap);
        await f.Process(3, T0.AddSeconds(2));
        AssertReview(Assert.Single(f.Mediator.Commands));
        await f.Process(4, T0.AddSeconds(2.1));
        Assert.Equal(2, f.Mediator.Commands.Count);
        Assert.True(f.Mediator.Commands[1].IsMatch);
    }

    [Fact]
    public async Task P21_TransientDatabaseFailureRecoversWithoutFilesystemEvent()
    {
        using var f = new Fixture();
        var db = DispatchProxy.Create<IFaceDatabase, FaultDatabase>();
        var proxy = (FaultDatabase)(object)db; proxy.Inner = f.Db; proxy.Available = false;
        var gallery = f.RealGallery(f.EnrollRoot, db); f.UseGallery(gallery);
        var loader = Reload(f);
        loader.Request(T0, immediate: true); loader.Tick(T0, default);
        Assert.Equal(GalleryFailure.DatabaseUnavailable, gallery.Health.Failure);
        await f.Process(1, T0); await f.Process(2, T0.AddSeconds(1));
        Assert.Empty(f.Mediator.Commands);
        proxy.Available = true;
        loader.Tick(T0.AddSeconds(4), default);
        Assert.Equal(GalleryLoadState.Failed, gallery.LoadState);
        loader.Tick(T0.AddSeconds(5), default); // no watcher event / request
        Assert.Equal(GalleryLoadState.Empty, gallery.LoadState);
        await f.Process(3, T0.AddSeconds(6));
        Assert.Empty(f.Mediator.Commands);
        await f.Process(4, T0.AddSeconds(6.3));
        Assert.False(Assert.Single(f.Mediator.Commands).IsMatch);
    }

    [Fact]
    public async Task P21_PersistentFailureHasBoundedBackoffAndCancellation()
    {
        using var f = new Fixture(); f.Gallery.ThrowLoad = true;
        var loader = Reload(f);
        loader.Request(T0, immediate: true);
        for (int second = 0; second < 135; second++)
        {
            for (int i = 0; i < 100; i++) loader.Request(T0.AddSeconds(second));
            loader.Tick(T0.AddSeconds(second), default);
        }
        Assert.Equal(5, f.Gallery.LoadCalls); // 0, 5, 15, 35, 75; next 135
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        loader.Tick(T0.AddDays(1), cancel.Token);
        Assert.Equal(5, f.Gallery.LoadCalls);
        await loader.RunAsync(TimeProvider.System, cancel.Token).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Single(f.Logger.Entries, x => x.Contains("Face gallery load failed"));
    }

    [Fact]
    public async Task P21_GalleryReloadIsSingleFlightAndCoalescesTrailingChanges()
    {
        using var f = new Fixture();
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        f.Gallery.BeforeLoad = () => { entered.Set(); if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException(); };
        var loader = Reload(f); loader.Request(T0, immediate: true);
        var load = Task.Run(() => loader.Tick(T0, default));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
            for (int i = 0; i < 100; i++) { loader.Request(T0); loader.Tick(T0, default); }
            Assert.Equal(1, f.Gallery.LoadCalls);
        }
        finally { release.Set(); await load.WaitAsync(TimeSpan.FromSeconds(5)); }
        f.Gallery.BeforeLoad = null;
        loader.Tick(T0.AddSeconds(2), default);
        Assert.Equal(2, f.Gallery.LoadCalls);
        loader.Tick(T0.AddDays(1), default);
        Assert.Equal(2, f.Gallery.LoadCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void P21_MissingAndCorruptModelsAreRestartRequiredEvenWithNoPhotos(bool corrupt)
    {
        using var f = new Fixture();
        string model = Path.Combine(f.Root, "missing-or-corrupt.onnx");
        if (corrupt) File.WriteAllBytes(model, new byte[] { 1, 2, 3 });
        using var detector = new OpenCvFaceDetector(model);
        var gallery = new OpenCvFaceGallery(NullLogger<OpenCvFaceGallery>.Instance, detector,
            f.Aligner, f.Embedder, f.Db, Options.Create(new RecognitionOptions { EnrollPath = f.EnrollRoot }));
        f.UseGallery(gallery);
        var loader = Reload(f); loader.Request(T0, immediate: true); loader.Tick(T0, default);
        Assert.True(gallery.Health.RestartRequired);
        Assert.False(gallery.Health.CanMatch);
        Assert.Contains(f.Db.GetDeviceHealths(), h => h.DeviceId == SystemHealthDeviceIds.RecognitionGallery && h.Details!.StartsWith("Restart required:"));
        int calls = 0;
        var stopped = new GalleryReloadCoordinator(() => { calls++; return gallery.Health; });
        stopped.Request(T0, true); stopped.Tick(T0, default);
        for (int i = 1; i <= 100; i++) { stopped.Request(T0.AddHours(i), true); stopped.Tick(T0.AddHours(i), default); }
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task P21_FlappingPublishesLatestStateWithinIntervalAndMemoryStaysCurrent()
    {
        using var f = new Fixture();
        var clock = new HealthClock(T0);
        typeof(CameraWorker).GetField("_recognitionClock", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(f.Worker, clock);
        var db = DispatchProxy.Create<IFaceDatabase, CountingHealthDatabase>();
        var proxy = (CountingHealthDatabase)(object)db; proxy.Inner = f.Db;
        typeof(CameraWorker).GetField("_database", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(f.Worker, db);
        f.Embedder.Mode = "null"; await f.Process(1, T0);
        Assert.False(f.CurrentHealth()); Assert.False(f.Health().IsOnline);
        for (int i = 2; i <= 20; i++)
        {
            clock.Now = T0.AddMilliseconds(i);
            f.Embedder.Mode = i % 2 == 0 ? "healthy" : "null";
            await f.Process(i, T0.AddMilliseconds(i));
            Assert.Equal(i % 2 == 0, f.CurrentHealth());
        }
        Assert.True(f.CurrentHealth()); Assert.False(f.Health().IsOnline); Assert.Equal(1, proxy.HealthWrites);
        clock.Now = T0.AddSeconds(15);
        typeof(CameraWorker).GetMethod("FlushRecognitionHealth", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(f.Worker, null);
        Assert.True(f.Health().IsOnline);
        Assert.Equal(3, proxy.HealthWrites); // camera publication + initial global gallery row
        Assert.Equal(2, f.HealthAlerts().Count());
    }

    [Fact]
    public async Task P21_CooldownSurvivesFailureAndOtherCameraConfirmsIndependently()
    {
        using var f = new Fixture(); f.Known(); f.Register(1, 2);
        await f.Process(1, T0); await f.Process(2, T0.AddMilliseconds(100));
        Assert.Single(f.Mediator.Commands);
        await f.Process(1, T0, cameraId: 2);
        f.Embedder.Mode = "throw"; await f.Process(3, T0.AddMilliseconds(200));
        f.Embedder.Mode = "healthy"; await f.Process(2, T0.AddMilliseconds(300), cameraId: 2);
        Assert.Equal(2, f.Mediator.Commands.Count);
        await f.Process(4, T0.AddMilliseconds(400)); await f.Process(5, T0.AddMilliseconds(500));
        Assert.Equal(2, f.Mediator.Commands.Count); // first camera cooldown survived
    }

    [Fact]
    public void P21_BadPhotoKeepsWatchlistAndDeletedPersonIsNotRestored()
    {
        using var f = new Fixture();
        var gallery = FaultIsolationGallery(f, goodPhoto: false);
        string folder = Path.Combine(f.EnrollRoot, $"person-{f.PersonId:D8}");
        // Test-owned directory only; rename models the supported category suffix.
        Directory.Move(folder, folder + " [BLACKLIST]");
        gallery.Load();
        int blacklist = f.Db.GetWatchlists().Single(w => w.Name == "Blacklist").Id;
        Assert.Contains(f.Db.GetWatchlistEntries(blacklist), e => e.PersonId == f.PersonId);
        f.Db.DeletePerson(f.PersonId);
        gallery.Load();
        Assert.DoesNotContain(f.Db.GetWatchlistEntries(blacklist), e => e.PersonId == f.PersonId);
        Assert.Null(gallery.Match(Vector()).PersonId);
    }

    [Fact]
    public void P21_InvalidCachedTemplateReembedsWithoutDisablingGallery()
    {
        using var f = new Fixture();
        string folder = Path.Combine(f.EnrollRoot, $"person-{f.PersonId:D8}"); Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "good.jpg"), new byte[] { 1 });
        var gallery = f.RealGallery(f.EnrollRoot); gallery.Load();
        var row = f.Db.LoadActiveEmbeddings().Single(e => e.SourceFile.StartsWith($"person-{f.PersonId:D8}/"));
        row.Embedding = new float[] { float.NaN }; f.Db.SaveFaceEmbedding(row);
        gallery.Load();
        Assert.Equal(f.PersonId, gallery.Match(Vector()).PersonId);
        Assert.Equal(GalleryLoadState.Degraded, gallery.LoadState);
        Assert.False(gallery.Health.HasCoverageGap);
        gallery.Load(); Assert.Equal(GalleryLoadState.Ready, gallery.LoadState);
    }

    [Fact]
    public void P21_LockedPhotoRecoversWithoutFolderEventAndDiagnosticsAreDeduplicated()
    {
        using var f = new Fixture();
        string folder = Path.Combine(f.EnrollRoot, $"person-{f.PersonId:D8}"); Directory.CreateDirectory(folder);
        string photo = Path.Combine(folder, "locked.jpg"); File.WriteAllBytes(photo, new byte[] { 1 });
        var logger = new RecordingLogger<OpenCvFaceGallery>();
        var gallery = new OpenCvFaceGallery(logger, new Detector(), f.Aligner, f.Embedder, f.Db,
            Options.Create(new RecognitionOptions { EnrollPath = f.EnrollRoot }));
        f.UseGallery(gallery); var loader = Reload(f);
        using (var locked = new FileStream(photo, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            loader.Request(T0, true); loader.Tick(T0, default);
            Assert.Equal(GalleryLoadState.Degraded, gallery.LoadState);
            loader.Tick(T0.AddSeconds(5), default);
            Assert.Equal(2, logger.Entries.Count(e => e.Contains("Enrollment input rejected:"))); // photo + identity coverage
            Assert.Contains(logger.Entries, e => e.Contains($"PersonId {f.PersonId}, source person-{f.PersonId:D8}/locked.jpg"));
            Assert.DoesNotContain(logger.Entries, e => e.Contains(f.Root) || e.Contains("sensitive-test-sentinel"));
        }
        loader.Tick(T0.AddSeconds(15), default);
        Assert.Equal(GalleryLoadState.Ready, gallery.LoadState);
        Assert.Equal(f.PersonId, gallery.Match(Vector()).PersonId);
    }

    [Theory]
    [InlineData(nameof(IFaceDatabase.GetPersons))]
    [InlineData(nameof(IFaceDatabase.LoadActiveEmbeddings))]
    [InlineData(nameof(IFaceDatabase.GetRecentAuditEntries))]
    [InlineData(nameof(IFaceDatabase.GetFaceProfiles))]
    [InlineData(nameof(IFaceDatabase.SaveFaceProfile))]
    [InlineData(nameof(IFaceDatabase.GetWatchlists))]
    public void P21_SystemicDatabaseFailuresCannotPublishHealthyEmpty(string method)
    {
        using var f = new Fixture();
        Directory.CreateDirectory(Path.Combine(f.EnrollRoot, $"person-{f.PersonId:D8}"));
        var db = DispatchProxy.Create<IFaceDatabase, FaultDatabase>();
        var proxy = (FaultDatabase)(object)db; proxy.Inner = f.Db; proxy.FailMethod = method;
        var gallery = f.RealGallery(f.EnrollRoot, db); gallery.Load();
        Assert.Equal(GalleryLoadState.Failed, gallery.LoadState);
        Assert.Equal(GalleryFailure.DatabaseUnavailable, gallery.Health.Failure);
        Assert.Throws<InvalidOperationException>(() => gallery.Match(Vector()));
    }

    [Fact]
    public void P21_DuplicateCanonicalIdentityIsSystemicAndLoggedOnce()
    {
        using var f = new Fixture();
        Directory.CreateDirectory(Path.Combine(f.EnrollRoot, $"person-{f.PersonId:D8} - first"));
        Directory.CreateDirectory(Path.Combine(f.EnrollRoot, $"person-{f.PersonId:D8} - second"));
        var logger = new RecordingLogger<OpenCvFaceGallery>();
        var gallery = new OpenCvFaceGallery(logger, new Detector(), f.Aligner, f.Embedder, f.Db,
            Options.Create(new RecognitionOptions { EnrollPath = f.EnrollRoot }));
        for (int i = 0; i < 20; i++) gallery.Load();
        Assert.Equal(GalleryFailure.IntegrityFailure, gallery.Health.Failure);
        Assert.Equal(2, logger.Entries.Count); // actionable diagnostic + classified unavailable transition
        Assert.Throws<InvalidOperationException>(() => gallery.Match(Vector()));
    }

    [Fact]
    public async Task P21_InactiveIdentityStillRejectedByProductionDecisionHandler()
    {
        using var f = new Fixture(); f.Known();
        var person = f.Db.GetPersonById(f.PersonId)!; person.Status = "Inactive"; f.Db.SavePerson(person);
        await f.Process(1, T0); await f.Process(2, T0.AddMilliseconds(100));
        Assert.True(Assert.Single(f.Mediator.Commands).IsMatch);
        Assert.Contains(f.Db.GetRecentAccessLogs(100), e => e.PersonId == f.PersonId && e.Decision == "Reject");
    }

    [Fact]
    public async Task P21_CancellationDuringLoadPreventsAllTrailingRetries()
    {
        using var f = new Fixture();
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        using var cancel = new CancellationTokenSource();
        f.Gallery.ThrowLoad = true;
        f.Gallery.BeforeLoad = () => { entered.Set(); if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException(); };
        var loader = Reload(f); loader.Request(T0, true);
        var task = Task.Run(() => loader.Tick(T0, cancel.Token));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
            loader.Request(T0); cancel.Cancel();
        }
        finally { release.Set(); await task.WaitAsync(TimeSpan.FromSeconds(5)); }
        for (int i = 1; i <= 100; i++) loader.Tick(T0.AddSeconds(i), cancel.Token);
        Assert.Equal(1, f.Gallery.LoadCalls);
    }

    [Fact]
    public async Task P21_HealthMaintenancePublishesWithoutFramesAndCancels()
    {
        using var f = new Fixture(); f.Gallery.ThrowLoad = true; f.LoadGallery();
        using var cancel = new CancellationTokenSource();
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var task = (Task)typeof(CameraWorker).GetMethod("RunRecognitionHealthAsync", flags)!.Invoke(f.Worker, new object[] { cancel.Token })!;
        Assert.Contains(f.Db.GetDeviceHealths(), row => row.DeviceId == SystemHealthDeviceIds.RecognitionGallery && !row.IsOnline);
        cancel.Cancel(); await task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Empty(f.Mediator.Commands);
    }

    [Theory]
    [InlineData("Degraded: coverage incomplete", true, HealthLevel.Warning, "Incomplete / review")]
    [InlineData("Restart required: repair models", false, HealthLevel.Critical, "Restart required")]
    [InlineData("Empty: successfully loaded", true, HealthLevel.Healthy, "Healthy empty")]
    public void P21_HealthStateControlsDashboardVerdict(string details, bool online, HealthLevel expected, string label)
    {
        var row = new DeviceHealth { IsOnline = online, Details = details, LastSeenUtc = T0 };
        var verdict = SystemHealthPolicy.EvaluateRecognition(row, T0);
        Assert.Equal(expected, verdict.Level); Assert.Equal(label, verdict.Label);
        Assert.Equal(expected, SystemHealthPolicy.Overall(new[] { HealthLevel.Healthy, verdict.Level }));
        Assert.Equal(HealthLevel.Critical, SystemHealthPolicy.EvaluateRecognition(row, T0.AddMinutes(3)).Level);
    }

    [Fact]
    public async Task P21_FlappingUsesBoundedWritesToDisposableSqlite()
    {
        using var f = new Fixture();
        using var sqlite = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, Path.Combine(f.Root, "health-only.db"));
        Assert.True(sqlite.IsAvailable);
        var clock = new HealthClock(T0);
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        typeof(CameraWorker).GetField("_recognitionClock", flags)!.SetValue(f.Worker, clock);
        var db = DispatchProxy.Create<IFaceDatabase, CountingHealthDatabase>();
        var proxy = (CountingHealthDatabase)(object)db; proxy.Inner = sqlite;
        typeof(CameraWorker).GetField("_database", flags)!.SetValue(f.Worker, db);
        for (int i = 0; i < 600; i++)
        {
            clock.Now = T0.AddMilliseconds(i * 100);
            f.Embedder.Mode = i % 2 == 0 ? "null" : "healthy";
            await f.Process(i + 1, clock.Now);
        }
        Assert.Equal(4, proxy.HealthWrites);
        Assert.True(f.CurrentHealth());
        clock.Now = T0.AddSeconds(60);
        typeof(CameraWorker).GetMethod("FlushRecognitionHealth", flags)!.Invoke(f.Worker, null);
        Assert.Equal(6, proxy.HealthWrites); // fifth camera heartbeat and first global row
        Assert.True(Assert.Single(sqlite.GetDeviceHealths(), row => row.DeviceId == "__recognition:camera:1__").IsOnline);
        Assert.Equal(2, sqlite.GetRecentAlerts(1000).Count(a => a.AlertSource == "Recognition health"));
        Assert.Empty(f.Mediator.Commands);
    }

    [Fact]
    public async Task P21_UncoveredIdentityNowRequiresReviewIndependentlyAcrossCameras()
    {
        using var f = new Fixture(); f.Register(1, 2);
        var gallery = FaultIsolationGallery(f, goodPhoto: true);
        int other = f.Db.SavePerson(new Person { Name = "Other enrollment", RegistrationNo = "OTHER", Status = "Active" });
        string folder = Path.Combine(f.EnrollRoot, $"person-{other:D8}"); Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "bad.jpg"), new byte[] { 0 });
        f.UseGallery(gallery); f.LoadGallery();
        Assert.Equal(other, Assert.Single(gallery.Health.UncoveredPersonIds!));
        Assert.Null(gallery.Match(Vector()).PersonId);
        Assert.True(gallery.Match(Vector()).CoverageIncomplete);
        await f.Process(1, T0); await f.Process(2, T0.AddMilliseconds(100));
        await f.Process(1, T0, cameraId: 2); await f.Process(2, T0.AddMilliseconds(100), cameraId: 2);
        Assert.Equal(2, f.Mediator.Commands.Count); Assert.All(f.Mediator.Commands, AssertReview);
    }

    [Fact]
    public void P21_LegacyPersonDatabaseFailureCannotBecomeHealthyEmpty()
    {
        using var f = new Fixture();
        Directory.CreateDirectory(Path.Combine(f.EnrollRoot, "Legacy isolated enrollment"));
        var db = DispatchProxy.Create<IFaceDatabase, FaultDatabase>();
        var proxy = (FaultDatabase)(object)db; proxy.Inner = f.Db; proxy.FailMethod = nameof(IFaceDatabase.SavePerson);
        var gallery = f.RealGallery(f.EnrollRoot, db); gallery.Load();
        Assert.Equal(GalleryFailure.DatabaseUnavailable, gallery.Health.Failure);
        Assert.Equal(GalleryLoadState.Failed, gallery.LoadState);
    }

    // ---- REC-1 R1: a photo rejected for its content is settled, not retried ----

    [Fact]
    public void R1_RejectedPhotoLoadsOnceAndIsNeverRetried()
    {
        using var f = new Fixture();
        var (gallery, detector, logger) = RejectingGallery(f, goodPhoto: true);
        f.UseGallery(gallery); var loader = Reload(f);
        loader.Request(T0, immediate: true); loader.Tick(T0, default);
        Assert.Equal(GalleryLoadState.Degraded, gallery.LoadState);
        Assert.Equal(1, gallery.Health.RejectedInputs);
        Assert.Equal(0, gallery.Health.RetryableInputs);
        Assert.Equal(f.PersonId, gallery.Match(Vector()).PersonId);
        // LIVE-1: the worker reloaded every ~61 s for one rejected photo. A whole
        // day of one-second ticks must not load again.
        for (int second = 1; second <= 86_400; second++) loader.Tick(T0.AddSeconds(second), default);
        Assert.Equal(1, logger.Entries.Count(e => e.Contains("Gallery loaded:")));
        Assert.Equal(1, detector.RejectedCalls);
        Assert.Equal(GalleryLoadState.Degraded, gallery.LoadState); // still reported honestly
    }

    [Fact]
    public void R1_ReplacingTheRejectedPhotoReloadsOnTheFolderEvent()
    {
        using var f = new Fixture();
        var (gallery, _, logger) = RejectingGallery(f, goodPhoto: true);
        f.UseGallery(gallery); var loader = Reload(f);
        loader.Request(T0, immediate: true); loader.Tick(T0, default);
        Assert.Equal(GalleryLoadState.Degraded, gallery.LoadState);
        File.WriteAllBytes(Path.Combine(f.EnrollRoot, $"person-{f.PersonId:D8}", "rejected.jpg"), new byte[] { 1, 2 });
        loader.Request(T0.AddMinutes(10)); // what the Enroll folder watcher does
        loader.Tick(T0.AddMinutes(10).AddSeconds(1), default);
        Assert.Equal(1, logger.Entries.Count(e => e.Contains("Gallery loaded:"))); // two-second settle delay
        loader.Tick(T0.AddMinutes(10).AddSeconds(2), default);
        Assert.Equal(2, logger.Entries.Count(e => e.Contains("Gallery loaded:")));
        Assert.Equal(GalleryLoadState.Ready, gallery.LoadState);
        Assert.Equal(0, gallery.Health.RejectedInputs);
        Assert.Equal(2, gallery.TemplateCount);
    }

    [Fact]
    public void R1_SettledRejectionIsNotDetectedAgainUntilTheBytesChange()
    {
        using var f = new Fixture();
        var (gallery, detector, logger) = RejectingGallery(f, goodPhoto: false);
        for (int i = 0; i < 5; i++)
        {
            gallery.Load();
            Assert.Equal(GalleryLoadState.Degraded, gallery.LoadState);
            Assert.Equal(1, gallery.Health.RejectedInputs);
            Assert.Equal(0, gallery.Health.RetryableInputs);
            Assert.Contains(f.PersonId, gallery.Health.UncoveredPersonIds!);
        }
        Assert.Equal(1, detector.RejectedCalls);
        Assert.Equal(1, logger.Entries.Count(e => e.Contains("reason FaceQualityRejected")));
        string photo = Path.Combine(f.EnrollRoot, $"person-{f.PersonId:D8}", "rejected.jpg");
        File.WriteAllBytes(photo, new byte[] { 0, 7 }); // different bytes, still no face
        gallery.Load(); gallery.Load();
        Assert.Equal(2, detector.RejectedCalls);
        File.Delete(photo); gallery.Load();
        File.WriteAllBytes(photo, new byte[] { 0, 7 }); // forgotten with the file: judged afresh
        gallery.Load();
        Assert.Equal(3, detector.RejectedCalls);
    }

    [Fact]
    public void R1_LockedPhotoIsReportedAsRetryable()
    {
        using var f = new Fixture();
        var (gallery, _, _) = RejectingGallery(f, goodPhoto: true);
        string good = Path.Combine(f.EnrollRoot, $"person-{f.PersonId:D8}", "good.jpg");
        using (var locked = new FileStream(good, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            gallery.Load();
            Assert.Equal(2, gallery.Health.RejectedInputs); // locked + rejected for content
            Assert.Equal(1, gallery.Health.RetryableInputs); // only the locked one can heal by itself
        }
        gallery.Load();
        Assert.Equal(1, gallery.Health.RejectedInputs);
        Assert.Equal(0, gallery.Health.RetryableInputs);
    }

    [Theory]
    [InlineData(GalleryLoadState.Degraded, 0, 1)]  // settled: one load
    [InlineData(GalleryLoadState.Degraded, 1, 5)]  // retryable: 0, 5, 15, 35, 75 s
    [InlineData(GalleryLoadState.Failed, 0, 5)]    // cannot match: always retried
    [InlineData(GalleryLoadState.Ready, 0, 1)]
    public void R1_CoordinatorRetriesOnlyWhatAnotherLoadCanHeal(GalleryLoadState state, int retryable, int expectedLoads)
    {
        int loads = 0;
        var health = new GalleryHealth(state,
            state == GalleryLoadState.Failed ? GalleryFailure.DatabaseUnavailable : GalleryFailure.None,
            RejectedInputs: state == GalleryLoadState.Degraded ? 1 : 0, RetryableInputs: retryable);
        var loader = new GalleryReloadCoordinator(() => { loads++; return health; });
        loader.Request(T0, immediate: true);
        for (int second = 0; second < 135; second++) loader.Tick(T0.AddSeconds(second), default);
        Assert.Equal(expectedLoads, loads);
    }

    // ---- REC-1 R1b: person records changed in the database, Enroll folder untouched ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void R1b_PersonChangedInTheDatabaseReloadsWithinAboutAMinute(bool sqlite)
    {
        using var f = new Fixture();
        using var file = sqlite
            ? new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, Path.Combine(f.Root, "r1b.db"))
            : null;
        IFaceDatabase db = file != null ? file : f.Db;
        int personId = db.SavePerson(new Person
        {
            Name = "Synthetic Original", RegistrationNo = "R1B-FLOW", PersonType = "Staff", Status = "Active",
            ValidFrom = T0, ValidTo = T0.AddYears(1)
        });
        string folder = Path.Combine(f.EnrollRoot, $"person-{personId:D8}");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "good.jpg"), new byte[] { 1 });

        var logger = new RecordingLogger<OpenCvFaceGallery>();
        var gallery = new OpenCvFaceGallery(logger, new Detector(), f.Aligner, f.Embedder, db,
            Options.Create(new RecognitionOptions { EnrollPath = f.EnrollRoot }));
        typeof(CameraWorker).GetField("_database", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(f.Worker, db);
        f.UseGallery(gallery); var loader = Reload(f);
        int Loads() => logger.Entries.Count(e => e.Contains("Gallery loaded:"));
        DateTime now = T0;
        void Advance(int seconds) { for (int s = 0; s < seconds; s++) { now = now.AddSeconds(1); loader.Tick(now, default); } }

        loader.Request(now, immediate: true); loader.Tick(now, default);
        Assert.Equal(GalleryLoadState.Ready, gallery.LoadState);
        Assert.Equal("Synthetic Original", gallery.Match(Vector()).PersonName);

        // Nothing changed: an hour of one-second ticks asks sixty times and never reloads.
        Advance(3600);
        Assert.Equal(1, Loads());

        // Renamed in the database only.
        var person = db.GetPersonById(personId)!; person.Name = "Synthetic Renamed"; db.SavePerson(person);
        Assert.Equal("Synthetic Original", gallery.Match(Vector()).PersonName); // stale until the next check
        Advance(61);
        Assert.Equal(2, Loads());
        Assert.Equal("Synthetic Renamed", gallery.Match(Vector()).PersonName);

        // Deactivated: noticed and reloaded, but an inactive person stays in the
        // gallery by design; RecordAccessEvent rejects them at event time.
        person = db.GetPersonById(personId)!; person.Status = "Inactive"; db.SavePerson(person);
        Advance(61);
        Assert.Equal(3, Loads());
        Assert.Equal(personId, gallery.Match(Vector()).PersonId);

        // Blacklisted in the database only: reloaded, and the Enroll folder (the
        // source of truth for the category) puts the watchlist back.
        int blacklist = db.GetWatchlists().Single(w => w.Name == "Blacklist").Id;
        db.SaveWatchlistEntry(new WatchlistEntry { WatchlistId = blacklist, PersonId = personId });
        Advance(61);
        Assert.Equal(4, Loads());
        Assert.DoesNotContain(db.GetWatchlistEntries(blacklist), e => e.PersonId == personId);
        Advance(600); // the load's own correction is not a change
        Assert.Equal(4, Loads());

        // Deleted in the database only: the loaded gallery still knows them...
        db.DeletePerson(personId);
        Assert.Equal(personId, gallery.Match(Vector()).PersonId);
        Advance(61); // ...until the next check.
        Assert.Equal(5, Loads());
        Assert.Null(gallery.Match(Vector()).PersonId);
        Advance(600);
        Assert.Equal(5, Loads());
    }

    [Fact]
    public void R1b_UnreadableDatabaseIsNotTreatedAsAChange()
    {
        using var f = new Fixture();
        var db = DispatchProxy.Create<IFaceDatabase, FaultDatabase>();
        var proxy = (FaultDatabase)(object)db; proxy.Inner = f.Db;
        string folder = Path.Combine(f.EnrollRoot, $"person-{f.PersonId:D8}");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "good.jpg"), new byte[] { 1 });
        var logger = new RecordingLogger<OpenCvFaceGallery>();
        var gallery = new OpenCvFaceGallery(logger, new Detector(), f.Aligner, f.Embedder, db,
            Options.Create(new RecognitionOptions { EnrollPath = f.EnrollRoot }));
        typeof(CameraWorker).GetField("_database", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(f.Worker, db);
        f.UseGallery(gallery); var loader = Reload(f);
        loader.Request(T0, immediate: true); loader.Tick(T0, default);
        Assert.Equal(GalleryLoadState.Ready, gallery.LoadState);

        proxy.FailMethod = nameof(IFaceDatabase.GetPersonRosterStamp);
        for (int s = 1; s <= 600; s++) loader.Tick(T0.AddSeconds(s), default);
        Assert.Equal(1, logger.Entries.Count(e => e.Contains("Gallery loaded:")));
        Assert.Equal(f.PersonId, gallery.Match(Vector()).PersonId); // last good gallery keeps serving
    }

    /// <summary>One person folder with rejected.jpg (no face found) and optionally good.jpg.</summary>
    private static (OpenCvFaceGallery Gallery, ContentDetector Detector, RecordingLogger<OpenCvFaceGallery> Logger)
        RejectingGallery(Fixture f, bool goodPhoto)
    {
        string folder = Path.Combine(f.EnrollRoot, $"person-{f.PersonId:D8}");
        Directory.CreateDirectory(folder);
        if (goodPhoto) File.WriteAllBytes(Path.Combine(folder, "good.jpg"), new byte[] { 1 });
        File.WriteAllBytes(Path.Combine(folder, "rejected.jpg"), new byte[] { 0 });
        var detector = new ContentDetector();
        var logger = new RecordingLogger<OpenCvFaceGallery>();
        return (new OpenCvFaceGallery(logger, detector, f.Aligner, f.Embedder, f.Db,
            Options.Create(new RecognitionOptions { EnrollPath = f.EnrollRoot })), detector, logger);
    }

    /// <summary>Synthetic bytes only: a leading 0 means "no face in this photo".</summary>
    private sealed class ContentDetector : IFaceDetector
    {
        public int RejectedCalls { get; private set; }
        public CoreFaceDetection[] Detect(byte[] bytes)
        {
            if (bytes[0] != 0) return new Detector().Detect(bytes);
            RejectedCalls++;
            return Array.Empty<CoreFaceDetection>();
        }
    }

    private sealed class HealthClock(DateTime now) : TimeProvider
    {
        public DateTime Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    private static WorkerReload Reload(Fixture f) => new(f);

    private sealed class WorkerReload
    {
        private readonly HealthClock _clock = new(T0);
        private readonly GalleryReloadCoordinator _loader;
        public WorkerReload(Fixture f)
        {
            var flags = BindingFlags.NonPublic | BindingFlags.Instance;
            typeof(CameraWorker).GetField("_recognitionClock", flags)!.SetValue(f.Worker, _clock);
            _loader = (GalleryReloadCoordinator)typeof(CameraWorker).GetField("_galleryReload", flags)!.GetValue(f.Worker)!;
        }
        public void Request(DateTime now, bool immediate = false) { _clock.Now = now; _loader.Request(now, immediate); }
        public void Tick(DateTime now, CancellationToken token) { _clock.Now = now; _loader.Tick(now, token); }
        public Task RunAsync(TimeProvider clock, CancellationToken token) => _loader.RunAsync(clock, token);
    }

    private static OpenCvFaceGallery FaultIsolationGallery(Fixture f, bool goodPhoto)
    {
        string folder = Path.Combine(f.EnrollRoot, $"person-{f.PersonId:D8}");
        Directory.CreateDirectory(folder);
        if (goodPhoto) File.WriteAllBytes(Path.Combine(folder, "good.jpg"), new byte[] { 1 });
        File.WriteAllBytes(Path.Combine(folder, "truncated.jpg"), new byte[] { 0 });
        // A copied dummy model lets the current production decoder reject the
        // truncated input before inference; no installed model or photo is used.
        string model = Path.Combine(f.Root, "decoder-test.onnx");
        File.WriteAllBytes(model, new byte[] { 0 });
        return new OpenCvFaceGallery(NullLogger<OpenCvFaceGallery>.Instance,
            new DecodeFailureDetector(model), f.Aligner, f.Embedder, f.Db,
            Options.Create(new RecognitionOptions { EnrollPath = f.EnrollRoot }));
    }

    private sealed class DecodeFailureDetector(string model) : IFaceDetector
    {
        public CoreFaceDetection[] Detect(byte[] bytes)
        {
            if (bytes[0] != 0) return new Detector().Detect(bytes);
            using var native = new OpenCvFaceDetector(model);
            return native.Detect(bytes);
        }
    }

    public class CountingHealthDatabase : DispatchProxy
    {
        public IFaceDatabase Inner { get; set; } = null!;
        public int HealthWrites { get; private set; }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IFaceDatabase.SaveDeviceHealth)) HealthWrites++;
            return method.Invoke(Inner, args);
        }
    }
}
