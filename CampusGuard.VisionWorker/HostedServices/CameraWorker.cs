using System.Collections.Concurrent;
using System.Threading.Channels;
using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Application.AccessLogs.Queries;
using CampusGuard.Core.Application.Unknowns;
using CampusGuard.Core.Application.Vehicles;
using CampusGuard.Core.Application.Vehicles.Queries;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Hardware;
using CampusGuard.VisionWorker.Clips;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Diagnostics;
using CampusGuard.VisionWorker.Pipeline;
using CampusGuard.Core.Application.Common;
using CampusGuard.Infrastructure.AI;
using CampusGuard.Infrastructure.AI.Anpr;
using CampusGuard.VisionWorker.Plates;
using CampusGuard.Infrastructure.Notifications;
using CampusGuard.Core.Application.SystemHealth;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenCvSharp;

namespace CampusGuard.VisionWorker.HostedServices;

public record CameraFrameTask(
    string CameraName, string Direction, string Purpose,
    byte[] FrameBytes, DateTime TimestampUtc,
    // Security role of the source camera - decides event classification.
    string OperationalPurpose = "Observation",
    bool IsEntryExitSource = false,
    string RuntimeKey = "",
    long PipelineGeneration = 0,
    long CaptureSequence = 0,
    // Capture connection that produced the frame (review finding F1 fence).
    long CaptureEpoch = 0,
    // OPS-2 (D20): Cameras.Id for settings keyed by camera Id; 0 = unknown (name rules only).
    int CameraId = 0)
{
    public CameraFrameOrder Order => new(
        string.IsNullOrWhiteSpace(RuntimeKey) ? CameraName : RuntimeKey,
        PipelineGeneration,
        CaptureSequence > 0 ? CaptureSequence : TimestampUtc.Ticks);
}

/// <summary>
/// Vision ingestion pipeline. Producers (one per configured camera)
/// capture frames into a bounded channel with DropOldest backpressure;
/// four shared consumers (each with its OWN detector - FaceDetectorYN
/// is not thread-safe) run detect -> quality gate -> align -> embed ->
/// gallery match, then hand the frame to the RecognitionStabilizer which
/// restores the field-calibrated behavior: identity hold, confirmed
/// Unknown, duplicate demotion and per camera+person cooldowns. Only
/// stabilizer-approved events reach the mediator/database.
///
/// Cameras come from configuration (MultiCamera list, falling back to
/// the legacy single-camera CameraSettings section) - nothing is
/// hardcoded. Camera events are honest about liveness: with the passive
/// PAD models enabled and loaded, every recorded face event carries a
/// REAL verdict (LivenessVerified + score, once per event); when the
/// feature is off, models are missing or the face is below
/// LivenessMinFacePx, events say NOT CHECKED (false/null). A verdict is
/// never invented.
///
/// Preview: available when exactly ONE camera is enabled with
/// ShowPreview (window affinity stays on that camera's single consumer
/// thread). Multi-camera preview arrives in M2; the dashboard is the
/// multi-camera viewer.
/// </summary>
public partial class CameraWorker : BackgroundService
{
    private readonly ILogger<CameraWorker> _logger;
    private readonly IServiceProvider _services;
    private readonly IMediator _mediator;
    private readonly IFaceDatabase _database;
    private readonly IFaceEmbedder _embedder;
    private readonly IFaceGallery _gallery;
    private readonly RecognitionStabilizer _stabilizer;
    private readonly ClipService _clips;
    private readonly CameraSettings _settings;
    private readonly MultiCameraSettings _multi;
    private readonly RecognitionSettings _recognition;
    private readonly LiveEventBroadcaster _broadcaster;
    private readonly AlertNotificationService _alerts;
    private readonly HealthAlertPublisher _healthAlerts;
    private readonly ILivenessDetector _liveness;
    private readonly bool _livenessEnforce;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _anprFrameSeq = new();
    private readonly PlateWatchlistService _plateWatchlist;
    private readonly AnprShadowAuditWriter _shadowAudit;

    private readonly Channel<CameraFrameTask> _channel;
    private readonly string _snapshotDir;
    // Native writer seam also permits isolated false/exception-path tests.
    private Func<string, Mat, bool> _writeFaceImage = static (path, image) => Cv2.ImWrite(path, image);
    // PERF-1: the ONE JPEG decode per processed face frame (see DecodedFrame).
    // Seam so tests can count decodes and prove no stage decodes again.
    private Func<byte[], Mat?> _decodeFrame = static bytes => Cv2.ImDecode(bytes, ImreadModes.Color);
    // PERF-1: validated detection-size cap (global + per camera name).
    private readonly FaceDetectionSizePolicy _faceDetectionSizes;
    // OPS-2 (D19): the validated MinDetectionScore. YuNet (registered in DI from the
    // same setting) and the quality gate below use this one value.
    private readonly FaceDetectionThreshold _detectionThreshold;
    // PERF-1: one log line per camera when its detector input size is first seen or changes.
    private readonly ConcurrentDictionary<string, (int Width, int Height, int MaxSide)> _loggedDetectionInput =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly string _plateCropDir;
    private readonly string _anprShadowCropDir;
    private readonly string _anprRejectedCandidateDir;
    private readonly string _anprRoiOverlayDir;

    private bool _recognitionActive;
    private volatile bool _galleryLoadFailed;
    private readonly TimeProvider _recognitionClock = TimeProvider.System;
    private readonly GalleryReloadCoordinator _galleryReload;
    public const int RecognitionHealthWriteSeconds = 15;
    private readonly ConcurrentDictionary<string, RecognitionHealthState> _recognitionHealth = new();
    private sealed class RecognitionHealthState
    {
        public readonly object Sync = new();
        public long Epoch;
        public long Sequence;
        public bool? Healthy;
        public RecognitionFailure Failure;
        public string Details = "Ready: awaiting fresh recognition evidence";
        public DateTime LastWriteUtc;
        public DateTime LastDegradedNoticeUtc;
        public DateTime LastRecoveredNoticeUtc;
    }
    private string? _previewCamera;
    private bool _windowShown;
    private DateTime _nextWindowCheckUtc = DateTime.MinValue;
    private FileSystemWatcher? _enrollWatcher;


    // U15.2: camera registry is live. Each enabled database camera owns a
    // cancellable producer session. The reconciler starts, stops or
    // restarts only the affected pipeline when the dashboard changes
    // Enabled, source, AI purpose or operational role.
    private readonly ConcurrentDictionary<string, CameraPipelineSession>
        _cameraPipelines =
            new(StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> _acknowledgedDisabledCameras =
        new(StringComparer.OrdinalIgnoreCase);

    private long _pipelineGeneration;
    private bool _previewWarningLogged;
    private int _anprUnavailableLogged;
    private bool _cameraRegistrySeedChecked;
    private List<CameraConfig> _lastCameraRegistrySnapshot = new();

    // One state owner per runtime camera/epoch, discarded on retirement. No inference lock.
    private sealed class AnprCameraState
    {
        public object Sync { get; } = new();
        public bool Retired;
        public long LastSequence;
        public DateTime LastCaptureUtc;
        public long Admitted, StaleOrDuplicate, Cancelled, WrongEpoch;
        // U20.1.1: independent rate gate for detector-crop diagnostics. It is
        // intentionally separate from operational event/consensus gates.
        public readonly AnprShadowCropDiagnosticGate _shadowCropGate = new();
        // U20.1.2: separate gate for rejected-candidate overlays so a false
        // detection cannot flood disk or suppress accepted-crop diagnostics.
        public readonly AnprShadowCropDiagnosticGate _candidateRejectGate = new();
        // U20.1.3: one activation/overlay record per camera and effective ROI.
        public readonly ConcurrentDictionary<string, string> _anprRoiLogged =
            new(StringComparer.OrdinalIgnoreCase);
        // R1: per-(camera, plate) cooldown + short per-camera floor, so a
        // different car within the window is no longer dropped.
        public readonly PlateEventGate _plateGate = new();
        // U19: noisy single-frame reads must reach temporal consensus before
        // they can consume cooldown, persist evidence or trigger watchlists.
        public readonly PlateConsensusGate _plateConsensus = new();
        // U19.4: O/Q glyph evidence must agree across multiple consensus cycles;
        // one noisy crop is never allowed to rewrite a genuine O to Q.
        public readonly PlateGlyphVoteGate _plateGlyphVotes = new();
        // U19.3: one canonical identity per active vehicle/camera session.
        // Confusion-equivalent rereads remain suppressed until true leave/re-entry.
        public readonly PlateCanonicalTrackGate _plateTrack = new();
        // U20.3: PP-OCRv6 can become operational only after strict exact
        // multi-variant evidence repeats on multiple independent frames.
        public readonly PlatePaddlePromotionGate _paddlePromotion = new();
        // U20.5: independent spatial scope per visible plate so two motorcycles
        // on one camera never share promotion, glyph or canonical track state.
        public readonly PlateSpatialTrackScopeResolver _plateSpatialScopes;
        // U20.6: keep plate-like reads and conservatively sample hard negatives,
        // while repeated blank/noisy detector crops no longer flood review data.
        public readonly AnprDatasetAdmissionGate _anprDatasetAdmission = new();

        public AnprCameraState(string scopeNamespace) =>
            _plateSpatialScopes = new PlateSpatialTrackScopeResolver(scopeNamespace);

        public void RetireScope(string scope)
        {
            _plateConsensus.Reset(scope);
            _plateGlyphVotes.Reset(scope);
            _plateTrack.Reset(scope);
            _paddlePromotion.Reset(scope);
            _plateGate.Reset(scope);
            _anprDatasetAdmission.Reset(scope);
            _candidateRejectGate.Reset(scope);
        }
    }

    private sealed class CameraPipelineSession
    {
        public CameraPipelineSession(
            CameraConfig config,
            long generation,
            CancellationTokenSource cancellation)
        {
            Config = config;
            Generation = generation;
            Cancellation = cancellation;
            Anpr = new AnprCameraState($"{CameraRuntimeConfiguration.RuntimeKey(config)}|epoch:{generation}");
        }

        public AnprCameraState Anpr { get; }
        public CameraConfig Config { get; }
        public long Generation { get; }
        public CancellationTokenSource Cancellation { get; }
        public Task WorkerTask { get; set; } = Task.CompletedTask;
    }

    public CameraWorker(
        ILogger<CameraWorker> logger,
        IServiceProvider services,
        IMediator mediator,
        IFaceDatabase database,
        IFaceEmbedder embedder,
        IFaceGallery gallery,
        RecognitionStabilizer stabilizer,
        ClipService clips,
        PlateWatchlistService plateWatchlist,
        AnprShadowAuditWriter shadowAudit,
        IOptions<CameraSettings> options,
        IOptions<MultiCameraSettings> multiOptions,
        IOptions<RecognitionSettings> recognitionOptions,
        LiveEventBroadcaster broadcaster,
        AlertNotificationService alerts,
        ILivenessDetector liveness,
        HealthAlertPublisher? healthAlerts = null)
    {
        _logger = logger;
        _services = services;
        _mediator = mediator;
        _database = database;
        _embedder = embedder;
        _gallery = gallery;
        _galleryReload = new GalleryReloadCoordinator(() =>
        {
            LoadFaceGallery();
            return _galleryLoadFailed && _gallery.Health.CanMatch
                ? new(GalleryLoadState.Failed, GalleryFailure.InfrastructureUnavailable) : _gallery.Health;
        }, () => _recognitionClock.GetUtcNow().UtcDateTime, PersonRosterChanged);
        _stabilizer = stabilizer;
        _clips = clips;
        _plateWatchlist = plateWatchlist;
        _shadowAudit = shadowAudit;
        _settings = options.Value;
        _multi = multiOptions.Value;
        _recognition = recognitionOptions.Value;
        _broadcaster = broadcaster;
        _alerts = alerts;
        // OPS-2c: the host registers the publisher; tests may leave it out.
        _healthAlerts = healthAlerts ?? new HealthAlertPublisher(
            database, alerts, NullHealthEventLog.Instance,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<HealthAlertPublisher>.Instance);
        _liveness = liveness;
        _livenessEnforce = string.Equals(
            _recognition.LivenessMode, "Enforce", StringComparison.OrdinalIgnoreCase);
        _faceDetectionSizes = FaceDetectionSizePolicy.From(
            _recognition.FaceDetectionMaxSidePx, _recognition.CameraFaceDetectionMaxSidePx,
            _recognition.CameraFaceDetectionMaxSidePxById);
        _detectionThreshold = FaceDetectionThreshold.From(_recognition.MinDetectionScore);

        // Small buffer on purpose: the consumer runs slightly slower than
        // capture, so a big buffer just accumulates LATENCY - the preview
        // ends up showing seconds-old frames and looks frozen. 8 frames
        // (<1s) with DropOldest keeps the pipeline on FRESH frames.
        _channel = Channel.CreateBounded<CameraFrameTask>(new BoundedChannelOptions(8)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleWriter = false,
            SingleReader = false
        }, dropped => _stabilizer.RecordDroppedFrame(dropped.Order, FrameDisposition.QueueOverflow));

        string dbPath = _recognition.DatabasePath;
        if (!Path.IsPathRooted(dbPath))
            dbPath = Path.Combine(AppContext.BaseDirectory, dbPath);

        _snapshotDir = Path.Combine(
            Path.GetDirectoryName(dbPath) ?? AppContext.BaseDirectory, "unknown");
        _plateCropDir = Path.Combine(
            Path.GetDirectoryName(dbPath) ?? AppContext.BaseDirectory, "plates");
        _anprShadowCropDir = Path.Combine(
            Path.GetDirectoryName(dbPath) ?? AppContext.BaseDirectory,
            "anpr-shadow",
            "crops");
        _anprRejectedCandidateDir = Path.Combine(
            Path.GetDirectoryName(dbPath) ?? AppContext.BaseDirectory,
            "anpr-shadow",
            "rejected");
        _anprRoiOverlayDir = Path.Combine(
            Path.GetDirectoryName(dbPath) ?? AppContext.BaseDirectory,
            "anpr-shadow",
            "roi");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("================================");
        _logger.LogInformation("Face Recognition Worker Started");
        _logger.LogInformation("================================");

        _logger.LogInformation(
            "Liveness (passive PAD): {State} | mode {Mode} | threshold {Threshold:F2} | min face {MinPx}px",
            !_recognition.LivenessEnabled ? "OFF"
                : _liveness.IsAvailable ? "ON" : "UNAVAILABLE (models missing)",
            _livenessEnforce ? "Enforce" : "Log",
            _recognition.LivenessThreshold, _recognition.LivenessMinFacePx);

        foreach (string warning in _faceDetectionSizes.Warnings)
            _logger.LogWarning("{Warning}", warning);
        foreach (string note in _faceDetectionSizes.Deprecations)
            _logger.LogWarning("{Deprecation}", note);
        if (_detectionThreshold.Warning is { } thresholdWarning)
            _logger.LogWarning("{Warning}", thresholdWarning);
        _logger.LogInformation(
            "Face detection score threshold: {Threshold} (RecognitionSettings:MinDetectionScore), used by the detector and the quality gate.",
            _detectionThreshold.Value);
        var anprRoiCheck = AnprCameraRoiResolver.Check(_recognition.AnprCameraRoiById, _recognition.AnprCameraRoi);
        foreach (string warning in anprRoiCheck.Warnings.Concat(anprRoiCheck.Deprecations))
            _logger.LogWarning("{Warning}", warning);
        _logger.LogInformation(
            "Face detection input cap (PERF-1): {Policy}. Alignment, liveness and evidence always use the full-resolution frame.",
            _faceDetectionSizes.Describe());

        _recognitionActive = _recognition.Enabled;

        if (_recognitionActive)
        {
            await _broadcaster.StartAsync(stoppingToken);
            _logger.LogInformation("Loading face gallery...");
            _galleryReload.Request(_recognitionClock.GetUtcNow().UtcDateTime, immediate: true);
            _galleryReload.Tick(_recognitionClock.GetUtcNow().UtcDateTime, stoppingToken);
            StartEnrollWatcher();

            _plateWatchlist.Load();
            _plateWatchlist.StartWatcher();
        }

        // Independent of faces and capture: retry and health loops do not open
        // cameras or send notifications. Synchronous native loads are awaited on
        // shutdown; cancellation prevents every subsequent retry.
        using var maintenanceCancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var galleryMaintenance = _recognitionActive
            ? Task.Run(() => _galleryReload.RunAsync(_recognitionClock, maintenanceCancellation.Token)) : Task.CompletedTask;
        var recognitionHealth = RunRecognitionHealthAsync(maintenanceCancellation.Token);
        var recognitionObservations = RunRecognitionObservationRetriesAsync(maintenanceCancellation.Token);
        var plateObservations = RunPlateObservationRetriesAsync(maintenanceCancellation.Token);

        // Four consumers is the existing supported ceiling. They remain
        // alive while the registry reconciler adds/removes producers, so
        // a camera can be enabled later without restarting VisionWorker.
        var consumers = Enumerable.Range(1, 4)
            .Select(_ => Task.Run(
                () => ConsumeAsync(stoppingToken),
                CancellationToken.None))
            .ToArray();

        try
        {
            await ReconcileCameraPipelinesAsync(
                stoppingToken,
                logInventory: true);

            using var timer =
                new PeriodicTimer(
                    TimeSpan.FromSeconds(3));

            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await ReconcileCameraPipelinesAsync(
                    stoppingToken,
                    logInventory: false);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal on shutdown.
        }
        finally
        {
            maintenanceCancellation.Cancel();
            await Task.WhenAll(galleryMaintenance, recognitionHealth, recognitionObservations, plateObservations);
            await StopAllCameraPipelinesAsync();

            _channel.Writer.TryComplete();

            try
            {
                await Task.WhenAll(consumers);
            }
            catch (OperationCanceledException)
            {
                // Normal on shutdown.
            }

            // Consumers stop on cancellation rather than draining inference.
            // Account for every remaining queued frame without processing it.
            DiscardQueuedFramesOnShutdown();

            foreach (var (key, counts) in _stabilizer.GetOrderingStatistics())
                _logger.LogInformation(
                    "Frame ordering {CameraKey}: applied={Applied}, stale={Stale}, retiredEpoch={Retired}, cancelled={Cancelled}, queueDropped={QueueDropped}, staleCapture={StaleCapture}, retiredCapture={RetiredCapture}.",
                    key, counts.Applied, counts.StaleResults, counts.InactiveEpochResults,
                    counts.CancelledResults, counts.QueueDrops, counts.StaleCaptureResults, counts.RetiredCaptureResults);

            _enrollWatcher?.Dispose();
            _plateWatchlist.StopWatcher();

            if (_previewCamera != null)
                TryDestroyWindow("Face Recognition - " + _previewCamera);

            _logger.LogInformation(
                "All camera pipelines stopped. Worker stopped.");
        }
    }

    private Task ReconcileCameraPipelinesAsync(
        CancellationToken stoppingToken,
        bool logInventory)
    {
        List<CameraConfig> cameras =
            ResolveCameras(logInventory);

        if (logInventory)
        {
            foreach (var cam in cameras)
            {
                _logger.LogInformation(
                    "Camera #{Id}: {Name} | Source: {Source} | Enabled: {Enabled} | Preview: {Preview} | Direction: {Direction} | Purpose: {Purpose} | Role: {OperationalPurpose} | EntryExitSource: {IsEntryExitSource}",
                    cam.Id,
                    cam.Name,
                    MaskSource(cam.Source),
                    cam.Enabled,
                    cam.ShowPreview,
                    cam.Direction,
                    cam.Purpose,
                    cam.OperationalPurpose,
                    cam.IsEntryExitSource);
            }

            // Cameras can be renamed on the dashboard; a stale per-camera cap
            // would otherwise silently apply to nothing.
            foreach (string key in _faceDetectionSizes.UnmatchedCameraKeys(cameras.Select(c => c.Name)))
            {
                _logger.LogWarning(
                    "RecognitionSettings:CameraFaceDetectionMaxSidePx has an entry for '{Key}' but no loaded camera has that name (renamed on the dashboard?); the entry is not applied.",
                    key);
            }

            // OPS-2 (D20): an Id entry for a deleted camera (or a typo) applies to nothing.
            var loadedIds = cameras.Select(c => c.Id).ToList();
            foreach (int id in _faceDetectionSizes.UnmatchedCameraIds(loadedIds))
            {
                _logger.LogWarning(
                    "RecognitionSettings:CameraFaceDetectionMaxSidePxById has an entry for camera Id {CameraId} but no loaded camera has that Id; the entry is not applied.",
                    id);
            }
            foreach (int id in AnprCameraRoiResolver.UnmatchedIds(_recognition.AnprCameraRoiById, loadedIds))
            {
                _logger.LogWarning(
                    "RecognitionSettings:AnprCameraRoiById has an entry for camera Id {CameraId} but no loaded camera has that Id; the entry is not applied.",
                    id);
            }
        }

        var allByKey =
            cameras.ToDictionary(
                CameraRuntimeConfiguration.RuntimeKey,
                StringComparer.OrdinalIgnoreCase);

        var desired =
            cameras
                .Where(camera => camera.Enabled)
                .ToDictionary(
                    CameraRuntimeConfiguration.RuntimeKey,
                    StringComparer.OrdinalIgnoreCase);

        foreach (var camera in cameras.Where(camera => !camera.Enabled))
        {
            string key =
                CameraRuntimeConfiguration.RuntimeKey(camera);

            if (_acknowledgedDisabledCameras.Add(key))
            {
                SaveHealth(
                    camera.Name,
                    online: false,
                    details: "Disabled in camera registry");
            }
        }

        foreach (string enabledKey in desired.Keys)
            _acknowledgedDisabledCameras.Remove(enabledKey);

        _acknowledgedDisabledCameras.RemoveWhere(
            key => !allByKey.ContainsKey(key));

        foreach (var activePair in _cameraPipelines.ToArray())
        {
            string key =
                activePair.Key;

            CameraPipelineSession running =
                activePair.Value;

            if (!desired.TryGetValue(
                    key,
                    out CameraConfig? wanted))
            {
                if (TryRetireCameraPipeline(key, running))
                {
                    string reason =
                        allByKey.ContainsKey(key)
                            ? "Disabled in camera registry"
                            : "Camera registration removed";

                    StopCameraPipeline(
                        key,
                        running,
                        reason);
                }

                continue;
            }

            if (CameraRuntimeConfiguration.RequiresRestart(
                    running.Config,
                    wanted))
            {
                if (TryRetireCameraPipeline(key, running))
                {
                    StopCameraPipeline(
                        key,
                        running,
                        "Configuration changed; pipeline restarting");
                }
            }
        }

        foreach (var desiredPair in desired)
        {
            if (_cameraPipelines.ContainsKey(
                    desiredPair.Key))
            {
                continue;
            }

            StartCameraPipeline(
                desiredPair.Key,
                desiredPair.Value,
                stoppingToken);
        }

        UpdatePreviewCamera(
            cameras.Where(camera => camera.Enabled).ToList());

        if (logInventory && desired.Count == 0)
        {
            _logger.LogWarning(
                "No enabled cameras in the registry. VisionWorker remains active and will start a pipeline when a camera is enabled.");
        }

        return Task.CompletedTask;
    }

    private void StartCameraPipeline(
        string runtimeKey,
        CameraConfig camera,
        CancellationToken stoppingToken)
    {
        var cancellation =
            CancellationTokenSource.CreateLinkedTokenSource(
                stoppingToken);

        long generation =
            Interlocked.Increment(
                ref _pipelineGeneration);

        var session =
            new CameraPipelineSession(
                camera,
                generation,
                cancellation);

        if (!_cameraPipelines.TryAdd(
                runtimeKey,
                session))
        {
            cancellation.Dispose();
            return;
        }

        _stabilizer.BeginCameraEpoch(runtimeKey, generation);
        if (_recognitionActive && !string.Equals(camera.Purpose, "Plate", StringComparison.OrdinalIgnoreCase))
            InitializeRecognitionHealth(runtimeKey, generation);

        _logger.LogInformation(
            "[{Camera}] Registry enabled/configured pipeline generation {Generation}.",
            camera.Name,
            generation);

        if (!string.Equals(camera.Purpose, "Plate", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogInformation(
                "[{Camera}] Face detection input cap: {MaxSide} (0 = full resolution).",
                camera.Name,
                _faceDetectionSizes.ResolveMaxSidePx(camera.Id, camera.Name));
        }

        session.WorkerTask =
            Task.Run(
                () => ProduceAsync(
                    camera,
                    runtimeKey,
                    generation,
                    cancellation.Token),
                CancellationToken.None);

        _ = session.WorkerTask.ContinueWith(
            _ => RemoveCompletedPipeline(
                runtimeKey,
                session),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private bool TryRetireCameraPipeline(string key, CameraPipelineSession session)
    {
        lock (session.Anpr.Sync)
        {
            session.Anpr.Retired = true;
            return _cameraPipelines.TryRemove(new KeyValuePair<string, CameraPipelineSession>(key, session));
        }
    }

    private void StopCameraPipeline(
        string runtimeKey,
        CameraPipelineSession session,
        string reason)
    {
        lock (session.Anpr.Sync) session.Anpr.Retired = true;
        _stabilizer.EndCameraEpoch(runtimeKey, session.Generation);
        try
        {
            session.Cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Completion can race a registry refresh.
        }

        SaveHealth(
            session.Config.Name,
            online: false,
            details: reason);

        _logger.LogInformation(
            "[{Camera}] Runtime pipeline stopped by registry reconciliation: {Reason}",
            session.Config.Name,
            reason);

        if (string.Equals(
                _previewCamera,
                session.Config.Name,
                StringComparison.Ordinal))
        {
            TryDestroyWindow(
                "Face Recognition - " +
                session.Config.Name);

            _previewCamera =
                null;
            _windowShown =
                false;
        }
    }

    private void RemoveCompletedPipeline(
        string runtimeKey,
        CameraPipelineSession completed)
    {
        if (_cameraPipelines.TryGetValue(
                runtimeKey,
                out CameraPipelineSession? current) &&
            ReferenceEquals(
                current,
                completed))
        {
            if (TryRetireCameraPipeline(runtimeKey, completed))
                _stabilizer.EndCameraEpoch(runtimeKey, completed.Generation);
        }

        completed.Cancellation.Dispose();
    }

    private async Task StopAllCameraPipelinesAsync()
    {
        CameraPipelineSession[] sessions =
            _cameraPipelines.Values.ToArray();

        foreach (var session in sessions)
        {
            lock (session.Anpr.Sync) session.Anpr.Retired = true;
            _stabilizer.EndCameraEpoch(
                CameraRuntimeConfiguration.RuntimeKey(session.Config), session.Generation);
        }

        _cameraPipelines.Clear();

        foreach (CameraPipelineSession session in sessions)
        {
            try
            {
                session.Cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already completed.
            }
        }

        try
        {
            await Task.WhenAll(
                sessions.Select(
                    session => session.WorkerTask));
        }
        catch (OperationCanceledException)
        {
            // Normal on shutdown.
        }
    }

    private void DiscardQueuedFramesOnShutdown()
    {
        while (_channel.Reader.TryRead(out var abandoned))
            _stabilizer.RecordDroppedFrame(abandoned.Order, FrameDisposition.Cancelled);
    }

    // Current capture connection per runtime camera, bumped on every successful
    // (re)connect by the producer. Frames from an earlier connection are fenced
    // (FrameDisposition.RetiredCapture) - review finding F1.
    private readonly ConcurrentDictionary<string, long> _captureEpochs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _legacyCredentialWarned = new(StringComparer.Ordinal);

    private long? CurrentCaptureEpoch(CameraFrameTask task) =>
        !string.IsNullOrWhiteSpace(task.RuntimeKey) && _captureEpochs.TryGetValue(task.RuntimeKey, out long epoch)
            ? epoch
            : null;

    private bool IsCurrentPipelineFrame(
        CameraFrameTask task)
    {
        if (string.IsNullOrWhiteSpace(
                task.RuntimeKey))
        {
            return true;
        }

        return
            _cameraPipelines.TryGetValue(
                task.RuntimeKey,
                out CameraPipelineSession? current) &&
            current.Generation ==
                task.PipelineGeneration;
    }

    private void UpdatePreviewCamera(
        IReadOnlyList<CameraConfig> enabled)
    {
        string? requested =
            enabled.Count == 1 &&
            enabled[0].ShowPreview
                ? enabled[0].Name
                : null;

        if (!string.Equals(
                requested,
                _previewCamera,
                StringComparison.Ordinal))
        {
            if (_previewCamera != null)
            {
                TryDestroyWindow(
                    "Face Recognition - " +
                    _previewCamera);
            }

            _previewCamera =
                requested;
            _windowShown =
                false;
            _nextWindowCheckUtc =
                DateTime.MinValue;
        }

        bool unsupportedPreview =
            requested == null &&
            enabled.Any(camera => camera.ShowPreview);

        if (unsupportedPreview &&
            !_previewWarningLogged)
        {
            _previewWarningLogged =
                true;

            _logger.LogWarning(
                "Preview windows are available in single-camera mode only (multi-camera preview arrives in M2); the dashboard is the multi-camera viewer.");
        }
        else if (!unsupportedPreview)
        {
            _previewWarningLogged =
                false;
        }
    }

    /// <summary>
    /// Makes the Enroll folder LIVE: adding, removing or renaming person
    /// folders/photos reloads the gallery within a few seconds - no worker
    /// restart. A rename to "Name [BLACKLIST]" takes effect while the
    /// camera keeps running.
    /// </summary>
    private void StartEnrollWatcher()
    {
        try
        {
            string root = _recognition.EnrollPath;
            if (!Path.IsPathRooted(root))
                root = Path.Combine(AppContext.BaseDirectory, root);

            Directory.CreateDirectory(root);

            _enrollWatcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName |
                               NotifyFilters.DirectoryName |
                               NotifyFilters.LastWrite
            };

            _enrollWatcher.Created += (_, _) => QueueGalleryReload();
            _enrollWatcher.Deleted += (_, _) => QueueGalleryReload();
            _enrollWatcher.Renamed += (_, _) => QueueGalleryReload();
            _enrollWatcher.Changed += (_, _) => QueueGalleryReload();
            _enrollWatcher.EnableRaisingEvents = true;

            _logger.LogInformation(
                "Enroll folder is LIVE: {Root} (changes reload the gallery " +
                "automatically, no restart needed).",
                root);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Enroll watcher could not start; folder changes will need a restart.");
        }
    }

    private void LoadFaceGallery()
    {
        // REC-1 R1b: read BEFORE the load, so a person change that lands while
        // the load runs still differs from this stamp at the next check.
        string roster = ReadPersonRosterStamp();
        try
        {
            _gallery.Load();
            _galleryLoadFailed = !_gallery.Health.CanMatch;
        }
        catch
        {
            if (!_galleryLoadFailed)
                _logger.LogWarning("Face gallery load failed; recognition is unavailable until a successful reload.");
            _galleryLoadFailed = true;
        }
        RememberPersonRoster(roster);
        UpdateGalleryHealth();
    }

    private void QueueGalleryReload() => _galleryReload.Request(_recognitionClock.GetUtcNow().UtcDateTime);

    private List<CameraConfig> ResolveCameras(bool logSource)
    {
        // The Cameras table (managed at /cameras on the dashboard) is
        // the source of truth. appsettings.json only SEEDS an empty
        // table - first run, or after a bin/obj clean wipes Data\ -
        // so existing deployments migrate themselves with no manual
        // step. This reads the SAME CameraDevice/IFaceDatabase.
        // GetCameras() the Cameras management page already writes to.
        List<CameraDevice> stored;

        try
        {
            stored = _database.GetCameras().ToList();
        }
        catch (Exception ex)
        {
            if (_cameraRegistrySeedChecked)
            {
                _logger.LogWarning(
                    ex,
                    "Could not refresh cameras from the database. Existing runtime pipelines are preserved until the registry becomes readable again.");

                return
                    _lastCameraRegistrySnapshot.ToList();
            }

            _logger.LogWarning(
                ex,
                "Could not read cameras from the database on startup - falling back to appsettings.");
            stored =
                new List<CameraDevice>();
        }

        if (stored.Count > 0)
        {
            _cameraRegistrySeedChecked =
                true;

            _lastCameraRegistrySnapshot =
                stored.Select(ToConfig).ToList();

            if (logSource)
            {
                _logger.LogInformation(
                    "Cameras loaded from database: {Count} (manage them on the dashboard's Cameras page).",
                    stored.Count);
            }

            return
                _lastCameraRegistrySnapshot.ToList();
        }

        if (_cameraRegistrySeedChecked)
        {
            _lastCameraRegistrySnapshot =
                new List<CameraConfig>();

            return
                new List<CameraConfig>();
        }

        _cameraRegistrySeedChecked =
            true;

        if (CameraSeedingDisabled(logSource))
            return new List<CameraConfig>();

        var seed = new List<CameraConfig>();

        if (_multi.Cameras.Count > 0)
        {
            if (logSource)
            {
                _logger.LogInformation(
                    "Multi-camera mode: {Count} camera(s) configured (seeding the database from appsettings).",
                    _multi.Cameras.Count);
            }

            seed.AddRange(_multi.Cameras);
        }
        else
        {
            if (logSource)
            {
                _logger.LogInformation(
                    "Single-camera mode (legacy CameraSettings section; seeding the database).");
            }

            seed.Add(new CameraConfig
            {
                Name = _settings.Name,
                Source = _settings.Source,
                Enabled = _settings.Enabled,
                ShowPreview = _settings.ShowPreview,
                Direction = "Entry"
            });
        }

        foreach (var cam in seed)
        {
            try
            {
                SeparateSeedCredential(cam);
                cam.Id =
                    _database.SaveCamera(new CameraDevice
                    {
                        Id = cam.Id,
                        Name = cam.Name,
                        Source = cam.Source,
                        SourceCredential = cam.SourceCredential,
                        Enabled = cam.Enabled,
                        ShowPreview = cam.ShowPreview,
                        Direction = cam.Direction,
                        Purpose = cam.Purpose,
                        OperationalPurpose = cam.OperationalPurpose,
                        IsEntryExitSource = cam.IsEntryExitSource,
                        AssociatedAccessPointId = cam.AssociatedAccessPointId,
                        RestrictedAreaId = cam.RestrictedAreaId,
                        DoorControllerId = cam.DoorControllerId
                    });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Could not seed camera {Name} into the database.", cam.Name);
            }
        }

        _lastCameraRegistrySnapshot =
            seed.ToList();

        return
            _lastCameraRegistrySnapshot.ToList();
    }

    /// <summary>
    /// The heart of the three-stream architecture: decide whether a face
    /// event from this camera is a formal ACCESS transaction or a plain
    /// OBSERVATION. Rules (spec, non-negotiable #1):
    ///  - Only a camera EXPLICITLY configured as a FaceAccess terminal
    ///    with IsEntryExitSource=true produces Access events. A known
    ///    match there = Verified access; an unknown face there is still
    ///    an ACCESS attempt (denied at the terminal) but Unverified.
    ///  - AiEntryExit cameras stay Observation until real crossing
    ///    analytics exist - a face appearance alone is insufficient.
    ///  - Every other camera (Observation, FaceMonitoring,
    ///    AccessVerification, RestrictedArea) produces Observations.
    /// </summary>
    private static (string Classification, string Verification) ClassifyFaceEvent(
        CameraFrameTask task, bool isKnownMatch)
    {
        // P0 SAFETY: every event from the normal camera / VisionWorker
        // facial-recognition pipeline is ALWAYS an Observation, regardless
        // of a camera's FaceAccess purpose. CCTV must never open a door or
        // count as a formal Entry/Exit. Formal facial ACCESS terminals will
        // enter through the device/access gateway (which sets Access +
        // Verified explicitly), not through this frame pipeline.
        _ = isKnownMatch;
        return (CampusGuard.Core.Domain.Common.EventClassification.Observation,
                CampusGuard.Core.Domain.Common.VerificationLevel.Unverified);
    }

    /// <summary>
    /// Run the passive liveness check for one stabilizer-approved face
    /// event. Returns (Verified, Score) where a NULL score means the
    /// check did not run (feature off, models unavailable, or the face
    /// is below LivenessMinFacePx - PAD verdicts on tiny crops are
    /// noise, so "not checked" is recorded instead of a guess). A
    /// present score with Verified=false is a FAILED check: presentation-
    /// attack suspect.
    /// </summary>
    private async Task<(bool Verified, double? Score)> RunLivenessAsync(
        CameraFrameTask task, DecodedFrame frame, CoreFaceDetection detection)
    {
        if (!_recognition.LivenessEnabled || !_liveness.IsAvailable)
            return (false, null);

        if (Math.Min(detection.Box.Width, detection.Box.Height) < _recognition.LivenessMinFacePx)
            return (false, null);

        try
        {
            // PERF-1: reuse the decoded frame (read-only, awaited to completion
            // before its owner disposes it); byte[] path for other implementations.
            var result = _liveness is IDecodedFrameLivenessDetector frameLiveness && frame.Mat is { } decoded
                ? await frameLiveness.VerifyLivenessAsync(decoded, detection)
                : await _liveness.VerifyLivenessAsync(task.FrameBytes, detection);
            bool verified = result.IsLive &&
                result.LivenessScore >= _recognition.LivenessThreshold;
            return (verified, Math.Round((double)result.LivenessScore, 4));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "[{Camera}] Liveness check failed - recording event as not-checked.",
                task.CameraName);
            return (false, null);
        }
    }

    private static CameraConfig ToConfig(CameraDevice device) => new()
    {
        Id = device.Id,
        Name = device.Name,
        Source = device.Source,
        SourceCredential = device.SourceCredential,
        Enabled = device.Enabled,
        ShowPreview = device.ShowPreview,
        Direction = device.Direction,
        Purpose = device.Purpose,
        OperationalPurpose = device.OperationalPurpose,
        IsEntryExitSource = device.IsEntryExitSource,
        AssociatedAccessPointId = device.AssociatedAccessPointId,
        RestrictedAreaId = device.RestrictedAreaId,
        DoorControllerId = device.DoorControllerId
    };

    private async Task ProduceAsync(
        CameraConfig cam,
        string runtimeKey,
        long generation,
        CancellationToken stoppingToken)
    {
        var adapter = new OpenCvCameraAdapter(runtimeKey, cam.Name)
        {
            HttpSourceIsLive = _settings.LiveHttpSources.Contains(cam.Source, StringComparer.Ordinal),
            StallTimeout = TimeSpan.FromSeconds(Math.Max(1, _settings.CaptureStallTimeoutSeconds)),
            MaxOutstandingStalledReaders = Math.Max(1, _settings.MaxOutstandingStalledReaders),
            // Per-camera digital crop-zoom: for a fixed wide-view camera,
            // narrow processing to the configured region and upscale it so
            // small/distant faces and plates clear the size gates. No entry
            // (or Enabled=false) => full frame, unchanged. PERF-1 runs it on
            // the captured Mat BEFORE the one JPEG encode instead of decoding
            // and re-encoding the fresh JPEG on every frame; the ROI image is
            // still what every downstream stage (faces, plates, clips) sees.
            // A bad ROI never blanks the camera - the adapter keeps the frame.
            PreEncodeTransform =
                _recognition.CameraRoi.TryGetValue(cam.Name, out var cameraRoi) && cameraRoi.Enabled
                    ? mat => CropZoomForCapture(cam.Name, mat, cameraRoi)
                    : null
        };

        _logger.LogInformation(
            "[{Camera}] Pipeline started. Source: {Source}", cam.Name, MaskSource(cam.Source));

        int consecutiveFailures = 0;
        // OPS-2c: the outage clock starts at the last delivered frame (persisted, so
        // a Worker restart keeps it); only a frame ends an outage, never a reconnect.
        var outage = new CameraOutageClock(cam.Name, ReadPersistedLastFrameUtc(cam.Name));
        DateTime lastHeartbeatUtc = DateTime.MinValue;
        int framesSinceHeartbeat = 0;
        long captureSequence = 0;
        long captureEpoch = 0;

        // Issue #1 (RTSP bad cseq) diagnostics: cheap counters surfaced in
        // the 30s heartbeat + dead-stream warnings. No per-frame logging.
        int reconnectCount = 0;
        bool everConnected = false;
        int emptyReadsSinceHeartbeat = 0;
        DateTime lastValidFrameUtc = DateTime.MinValue;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (!adapter.IsConnected)
                {
                    try
                    {
                        if (adapter.IsStalled)
                        {
                            // Review finding F1: the reader latched a stall by the clock
                            // (blocked native read / no frame). Retire it and reconnect;
                            // anything it still returns is discarded by the reader itself.
                            var stallStats = adapter.StallStats;
                            _logger.LogWarning(
                                "[{Camera}] Capture stalled: {Reason}. Retiring the reader and reconnecting " +
                                "(stalls so far {Stalls}, buffered frames discarded {Stale}, retired readers still blocked {Outstanding}).",
                                cam.Name, adapter.StallReason, stallStats.Stalls + 1, stallStats.StaleDiscarded, adapter.OutstandingStalledReaders);
                            SaveHealth(
                                cam.Name,
                                online: false,
                                reconnectCount: reconnectCount,
                                emptyReads: emptyReadsSinceHeartbeat,
                                details: "Capture stalled",
                                lastFrameUtc: outage.LastFrameUtc);
                            ObserveCameraOutage(cam, outage);
                        }

                        // SEC-1: the credential is composed in at connect time only;
                        // an unreadable one throws here, before any connection attempt.
                        await adapter.ConnectAsync(ResolveConnectSource(cam));
                        captureEpoch++;
                        _captureEpochs[runtimeKey] = captureEpoch;
                        consecutiveFailures = 0;

                        if (everConnected) reconnectCount++;
                        everConnected = true;

                        _logger.LogInformation("[{Camera}] Connected.", cam.Name);

                        // One line per (re)connect proving what was actually
                        // requested and opened - backend, geometry, and the
                        // exact FFmpeg options in force (never guesswork).
                        _logger.LogInformation(
                            "[{Camera}] Capture: backend={Backend}, {Width}x{Height} @ {Fps} fps reported, " +
                            "open={OpenMs} ms, bufferSize=1 accepted={BufferSizeAccepted}, " +
                            "ffmpegOptions='{Options}' (source: {OptionsSource}).",
                            cam.Name,
                            adapter.LastBackendName,
                            adapter.FrameWidth,
                            adapter.FrameHeight,
                            adapter.ReportedFps,
                            adapter.LastOpenMs,
                            adapter.BufferSizeAccepted,
                            FfmpegCaptureDefaults.AppliedOptions,
                            FfmpegCaptureDefaults.AppliedSource);

                        SaveHealth(
                            cam.Name,
                            online: true,
                            reconnectCount: reconnectCount,
                            emptyReads: emptyReadsSinceHeartbeat,
                            resolution: adapter.FrameWidth > 0 && adapter.FrameHeight > 0
                                ? $"{adapter.FrameWidth}x{adapter.FrameHeight}"
                                : null,
                            details: "Connected",
                            lastFrameUtc: outage.LastFrameUtc);

                        // OPS-2c: a reconnect alone does not end an outage; the next frame does.
                    }
                    catch (Exception ex)
                    {
                        consecutiveFailures++;
                        int baseDelay = _settings.ReconnectDelaySeconds > 0 ? _settings.ReconnectDelaySeconds : 5;
                        // Exponential backoff: 5, 10, 20, 40, 60 (max 60 seconds)
                        int delaySeconds = Math.Min(60, baseDelay * (int)Math.Pow(2, Math.Min(10, consecutiveFailures - 1)));

                        _logger.LogError(
                            "[{Camera}] Connection failed: {Error}. Retrying in {Delay}s...",
                            cam.Name, MaskSource(ex.Message), delaySeconds);

                        SaveHealth(
                            cam.Name,
                            online: false,
                            reconnectCount: reconnectCount,
                            emptyReads: emptyReadsSinceHeartbeat,
                            details: ex is CameraCredentialUnavailableException
                                ? "Credential unreadable"
                                : "Connection failed",
                            lastFrameUtc: outage.LastFrameUtc);

                        ObserveCameraOutage(cam, outage);

                        await Task.Delay(
                            TimeSpan.FromSeconds(delaySeconds),
                            stoppingToken);
                        continue;
                    }
                }

                byte[]? frame = await adapter.CaptureFrameAsync();

                if (frame == null)
                {
                    consecutiveFailures++;
                    emptyReadsSinceHeartbeat++;

                    if (consecutiveFailures >= _settings.MaxConsecutiveFrameFailures)
                    {
                        double lastGoodAgeSec = lastValidFrameUtc == DateTime.MinValue
                            ? -1
                            : Math.Round((DateTime.UtcNow - lastValidFrameUtc).TotalSeconds, 0);

                        _logger.LogWarning(
                            "[{Camera}] {Count} consecutive frame failures - treating stream as dead " +
                            "(last good frame: {LastGoodAgeSec}s ago; -1 = never). " +
                            "Reconnecting in {Delay}s...",
                            cam.Name, consecutiveFailures, lastGoodAgeSec, _settings.ReconnectDelaySeconds);

                        await adapter.DisconnectAsync();
                        SaveHealth(
                            cam.Name,
                            online: false,
                            reconnectCount: reconnectCount,
                            emptyReads: emptyReadsSinceHeartbeat,
                            details: "Frame stream stopped",
                            lastFrameUtc: outage.LastFrameUtc);
                        ObserveCameraOutage(cam, outage);
                        consecutiveFailures = 0;

                        await Task.Delay(
                            TimeSpan.FromSeconds(_settings.ReconnectDelaySeconds),
                            stoppingToken);
                    }
                    else
                    {
                        await Task.Delay(_settings.FrameIntervalMs, stoppingToken);
                    }

                    continue;
                }

                consecutiveFailures = 0;

                // Drained network streams carry the time the frame was decoded
                // (monotonic per reader); USB/file sources keep the read time.
                var frameUtc = adapter.IsDrainingStream && adapter.LastFrameCapturedUtc is DateTime decodedUtc
                    ? decodedUtc
                    : DateTime.UtcNow;
                lastValidFrameUtc = frameUtc;
                if (outage.ObserveFrame(frameUtc) is { } outageEnd)
                    CameraOutageEnded(cam, outageEnd);

                // Heartbeat: a healthy camera proves it every ~30s (with
                // measured FPS). Without this, LastSeenUtc froze at connect
                // time and a dead WORKER left an eternal 'Online' lie on the
                // dashboard - the web side now treats stale rows as Stale.
                framesSinceHeartbeat++;
                if ((frameUtc - lastHeartbeatUtc).TotalSeconds >= 30)
                {
                    double? fps = lastHeartbeatUtc == DateTime.MinValue
                        ? null
                        : Math.Round(framesSinceHeartbeat / (frameUtc - lastHeartbeatUtc).TotalSeconds, 1);
                    SaveHealth(
                        cam.Name,
                        online: true,
                        fps: fps,
                        reconnectCount: reconnectCount,
                        emptyReads: emptyReadsSinceHeartbeat,
                        resolution: adapter.FrameWidth > 0 && adapter.FrameHeight > 0
                            ? $"{adapter.FrameWidth}x{adapter.FrameHeight}"
                            : null,
                        details: "Streaming",
                        lastFrameUtc: outage.LastFrameUtc);

                    _logger.LogInformation(
                        "[{Camera}] Stream health: {Fps} fps measured, " +
                        "emptyReads(last 30s)={EmptyReads}, reconnects(total)={Reconnects}.",
                        cam.Name, fps?.ToString("0.0") ?? "n/a",
                        emptyReadsSinceHeartbeat, reconnectCount);

                    if (adapter.IsDrainingStream)
                    {
                        var drain = adapter.DrainStats;
                        _logger.LogInformation(
                            "[{Camera}] Capture drain: decoded {Decoded}, skipped stale {Skipped}, handed off {HandedOff} (cumulative); last hand-off age {AgeMs:F0} ms.",
                            cam.Name, drain.Decoded, drain.SkippedStale, drain.HandedOff, adapter.LastHandoffAgeMs);
                        var stall = adapter.StallStats;
                        _logger.LogInformation(
                            "[{Camera}] Capture freshness: stalls {Stalls}, buffered frames discarded {Stale}, retired readers still blocked {Outstanding}; stall timeout {StallTimeout}s, max frame age {MaxAge}s.",
                            cam.Name, stall.Stalls, stall.StaleDiscarded, adapter.OutstandingStalledReaders,
                            _settings.CaptureStallTimeoutSeconds, _settings.MaxFrameAgeSeconds);
                    }

                    lastHeartbeatUtc = frameUtc;
                    framesSinceHeartbeat = 0;
                    emptyReadsSinceHeartbeat = 0;
                }

                await _channel.Writer.WriteAsync(
                    new CameraFrameTask(
                        cam.Name,
                        cam.Direction,
                        cam.Purpose,
                        frame,
                        frameUtc,
                        cam.OperationalPurpose,
                        cam.IsEntryExitSource,
                        runtimeKey,
                        generation,
                        ++captureSequence,
                        captureEpoch,
                        CameraId: cam.Id),
                    stoppingToken);

                _clips.Push(cam.Name, frame, frameUtc);

                await Task.Delay(_settings.FrameIntervalMs, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal on shutdown.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[{Camera}] Producer crashed.", cam.Name);
        }
        finally
        {
            try
            {
                await adapter.DisconnectAsync();
            }
            catch
            {
                // Best effort on shutdown.
            }

            adapter.Dispose();
            _captureEpochs.TryRemove(runtimeKey, out _);
            _logger.LogInformation("[{Camera}] Pipeline stopped.", cam.Name);
        }
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        var detector = _services.GetRequiredService<IFaceDetector>();
        var aligner = _services.GetRequiredService<IFaceAligner>();
        AnprEngine? anpr =
            _services.GetService<AnprEngine>();

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (_channel.Reader.TryRead(out var task))
                {
                    try
                    {
                        await ProcessFrameAsync(task, detector, aligner, anpr, stoppingToken);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex,
                            "[{Camera}] Error processing frame.", task.CameraName);
                    }
                }
                else
                {
                    // No frames in queue. If a preview window is active, pump the OpenCV GUI loop
                    // to prevent it from hanging/freezing during stream reconnects or idle periods.
                    if (_previewCamera != null)
                    {
                        Cv2.WaitKey(1);
                    }

                    // Pacing delay to avoid high CPU spin when the channel is empty
                    await Task.Delay(10, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal on shutdown.
        }
        finally
        {
            (detector as IDisposable)?.Dispose();
            (aligner as IDisposable)?.Dispose();
            anpr?.Dispose();
        }
    }

    // Projection failure may suppress live display, never another face's durable
    // observation. Polling reads the receipt again; do not invent a false status.
    private void BroadcastRecognitionObservation(AccessLogDto row)
    {
        try
        {
            var projected = new AccessAuthorityProjection(_database).Apply(row);
            _ = _broadcaster.BroadcastEventAsync(projected);
        }
        catch (Exception ex)
        {
            _logger.LogDebug("Live authority projection unavailable for observation {EventId} ({FailureType}); persisted observation retained for query refresh.",
                row.Id, ex.GetType().Name);
        }
    }

    private async Task ProcessFrameAsync(
        CameraFrameTask task,
        IFaceDetector detector,
        IFaceAligner aligner,
        IAnprEngine? anpr,
        CancellationToken stoppingToken)
    {
        if (stoppingToken.IsCancellationRequested || !IsCurrentPipelineFrame(task))
        {
            _stabilizer.RecordDroppedFrame(task.Order, stoppingToken.IsCancellationRequested
                ? FrameDisposition.Cancelled : FrameDisposition.InactiveEpoch);
            return;
        }

        // Review finding F1: work from a retired capture connection, or a queued
        // frame that aged past MaxFrameAgeSeconds, never advances confirmation,
        // cooldowns, observations or access decisions.
        if (CaptureAdmission.Evaluate(task.CaptureEpoch, CurrentCaptureEpoch(task), task.TimestampUtc, DateTime.UtcNow,
                TimeSpan.FromSeconds(Math.Max(1, _settings.MaxFrameAgeSeconds))) is FrameDisposition fenced)
        {
            _stabilizer.RecordDroppedFrame(task.Order, fenced);
            return;
        }

        bool doFace = task.Purpose is "Face" or "Both";
        bool doPlate = task.Purpose is "Plate" or "Both";

        if (doPlate && anpr == null)
        {
            if (Interlocked.Exchange(
                    ref _anprUnavailableLogged,
                    1) == 0)
            {
                _logger.LogWarning(
                    "A camera requests plate recognition but no ANPR engine is registered (UseMockAI=true?) - plate reading will be skipped.");
            }

            doPlate =
                false;
        }

        // ANPR frame stride: plates do not need every frame - a gate car
        // is visible for seconds. Every Nth frame cuts plate-pipeline CPU
        // to 1/N with no practical detection loss.
        if (doPlate && _settings.AnprFrameStride > 1)
        {
            int seq = _anprFrameSeq.AddOrUpdate(task.CameraName, 1, (_, v) => v + 1);
            doPlate = (seq % _settings.AnprFrameStride) == 0;
        }

        if (doPlate && anpr != null)
            await ProcessPlateAsync(task, anpr, stoppingToken);

        if (!doFace)
            return;

        // PERF-1 decode-once: the single decoded Mat for this frame. OWNERSHIP
        // RULE: this `using` scopes it to ProcessFrameAsync, so it is disposed
        // only after every awaited stage below has completed. Stages receive it
        // read-only inside synchronous or awaited calls and never retain it;
        // overlays draw on a clone; background work (clips, broadcasts,
        // retries) never receives it. See DecodedFrame.
        using var sharedFrame = new DecodedFrame(task.FrameBytes, _decodeFrame);

        RecognitionFailure failure = RecognitionFailure.None;
        CoreFaceDetection[] faces = Array.Empty<CoreFaceDetection>();
        if (!detector.IsAvailable || (_recognitionActive && !_embedder.IsAvailable))
            failure = RecognitionFailure.ModelUnavailable;
        else if (_recognitionActive && (_galleryLoadFailed || !_gallery.Health.CanMatch))
            failure = RecognitionFailure.GalleryUnavailable;
        else
        {
            try
            {
                if (detector is IDecodedFrameFaceDetector frameDetector)
                {
                    // Detect on a downscaled copy when this camera's cap says
                    // so; boxes come back in full-frame pixels, so every later
                    // stage still works on full-resolution crops.
                    if (sharedFrame.Mat is not { } decoded)
                        throw new InvalidFaceInputException();
                    int maxSide = _faceDetectionSizes.ResolveMaxSidePx(task.CameraId, task.CameraName);
                    faces = frameDetector.Detect(decoded, maxSide);
                    LogDetectionInputOnce(task.CameraName, decoded, frameDetector.LastDetectionInputSize, maxSide);
                }
                else
                {
                    faces = detector.Detect(task.FrameBytes);
                }
                if (faces == null)
                {
                    faces = Array.Empty<CoreFaceDetection>();
                    failure = RecognitionFailure.DetectionFailed;
                }
            }
            catch (FaceModelUnavailableException) { failure = RecognitionFailure.ModelUnavailable; }
            catch
            {
                failure = RecognitionFailure.DetectionFailed;
            }
        }

        var quality = new bool[faces.Length];
        var matches = new FaceMatch?[faces.Length];
        // REC-1 R3: kept only while the offline harness observes (null in production).
        var probeResults = _evaluationProbe != null ? new FaceRecognitionResult?[faces.Length] : null;
        // REC-1 R4: embeddings and quality weights for per-track fusion (null with the flag off).
        var fusionSamples = _recognitionActive && _recognition.TrackFusionEnabled
            ? new TrackFusionSample?[faces.Length] : null;
        bool validRecognition = false;
        for (int i = 0; i < faces.Length && failure == RecognitionFailure.None; i++)
        {
            quality[i] =
                Math.Min(faces[i].Box.Width, faces[i].Box.Height) >= _recognition.MinFaceSizePx &&
                faces[i].Score >= _detectionThreshold.Value;

            if (_recognitionActive && quality[i])
            {
                var result = TryMatch(task.FrameBytes, sharedFrame, faces[i], aligner);
                if (probeResults != null) probeResults[i] = result;
                if (fusionSamples != null && result.Embedding != null && result.Match != null)
                    fusionSamples[i] = new(result.Embedding, TrackFusion.QualityWeight(faces[i], result.Sharpness));
                matches[i] = result.Match;
                quality[i] = result.Outcome != RecognitionOutcome.QualityRejected;
                failure = result.Failure;
                validRecognition |= result.Outcome is RecognitionOutcome.Known or RecognitionOutcome.Unknown or RecognitionOutcome.CoverageReview;
            }
        }

        var galleryHealth = _gallery.Health;
        bool coverageIncomplete = _recognitionActive && (galleryHealth.HasCoverageGap || matches.Any(m => m?.CoverageIncomplete == true));
        // A reload may cross inference. Never admit old complete-gallery evidence
        // into a repaired gallery's confirmation streak.
        for (int i = 0; i < matches.Length; i++)
            if (matches[i] is { } match && !coverageIncomplete && match.CoverageRevision != galleryHealth.CoverageRevision)
            { matches[i] = null; quality[i] = false; }
        var frame = _stabilizer.Apply(
            task.CameraName, task.TimestampUtc, faces, matches, quality, _recognitionActive,
            task.Order, stoppingToken, failure, validRecognition, coverageIncomplete, galleryHealth.CoverageRevision,
            fusionSamples != null ? new TrackFusionInput(fusionSamples, MatchFusedEmbedding) : null);
        if (frame.Disposition != FrameDisposition.Applied)
        {
            _logger.LogDebug(
                "Discarded face result for {CameraKey}: epoch={Epoch}, sequence={Sequence}, reason={Reason}.",
                task.Order.CameraKey, task.PipelineGeneration, task.Order.Sequence, frame.Disposition);
            return;
        }

        _evaluationProbe?.OnFaceFrame(new Evaluation.FaceEvalFrame(task, faces, probeResults!, frame, failure));

        if (_recognitionActive || failure != RecognitionFailure.None)
            ReportRecognitionHealth(task, failure, validRecognition);
        if (failure != RecognitionFailure.None)
            return; // no evidence, event, alert or access-correlation work

        bool CanPublishRecognitionResult()
        {
            var current = _gallery.Health;
            return !stoppingToken.IsCancellationRequested && IsCurrentPipelineFrame(task) &&
                (!_recognitionActive || (!_galleryLoadFailed && current.CanMatch &&
                    current.CoverageRevision == galleryHealth.CoverageRevision));
        }

        Mat? mat = null;

        try
        {
            foreach (var face in frame.Faces)
            {
                if (!CanPublishRecognitionResult())
                    return;

                if (face.FireReviewEvent)
                {
                    mat ??= sharedFrame.Mat;
                    string? snapshotFile = null;
                    if ((_recognition.SaveUnknownSnapshots || _recognition.SaveMatchSnapshots) && mat != null && !mat.Empty())
                        snapshotFile = SaveMatchSnapshot(mat, face.Face.Box, task.TimestampUtc, task.CameraName,
                            $"coverage-review-{face.Face.Box.X}-{face.Face.Box.Y}", identityVerified: false);
                    string? clipFile = _recognition.ClipOnUnknown ? _clips.Trigger(task.CameraName, "coverage-review") : null;
                    var savedLog = await PersistRecognitionObservationAsync(face.Reservation!, task, galleryHealth.CoverageRevision, new RecordAccessEventCommand(
                        PersonId: null, UnknownPersonId: null, CameraId: task.CameraName,
                        Similarity: face.Similarity, IsMatch: false, Direction: task.Direction,
                        LivenessVerified: false, LivenessScore: null, Category: IdentityReview.CoverageIncomplete,
                        ClipFile: clipFile, EventClassification: EventClassification.Observation,
                        VerificationLevel: VerificationLevel.Unverified, SnapshotFile: snapshotFile,
                        CameraRuntimeKey: task.Order.CameraKey), stoppingToken);
                    if (savedLog == null) continue;
                    BroadcastRecognitionObservation(new AccessLogDto(
                        savedLog.Id, savedLog.TimestampUtc.ToLocalTime(), IdentityReview.Label, IdentityReview.Reason,
                        "", savedLog.CameraId, savedLog.Similarity, false, savedLog.Direction,
                        savedLog.LivenessVerified, savedLog.LivenessScore, savedLog.Decision, savedLog.Category,
                        savedLog.ClipFile, null, savedLog.EventClassification, savedLog.VerificationLevel,
                        savedLog.RelatedEventId, savedLog.SnapshotFile));
                }
                else if (face.FireKnownEvent)
                {
                    mat ??= sharedFrame.Mat;

                    string? snapshotFile = null;
                    if (_recognition.SaveMatchSnapshots && mat != null && !mat.Empty())
                    {
                        snapshotFile = SaveMatchSnapshot(
                            mat, face.Face.Box, task.TimestampUtc, task.CameraName, face.Identity);
                    }

                    string? clipFile =
                        face.Category == PersonCategory.Blacklist && _recognition.ClipOnBlacklist
                            ? _clips.Trigger(task.CameraName, "blacklist")
                            : null;

                    int? matchedPersonId = face.PersonId;
                    var matchedPerson = matchedPersonId.HasValue
                        ? _database.GetPersonById(matchedPersonId.Value)
                        : null;

                    var knownClass = ClassifyFaceEvent(task, isKnownMatch: true);
                    var liveness = await RunLivenessAsync(task, sharedFrame, face.Face);
                    // Reload/reconfiguration can complete while PAD is awaiting.
                    if (!CanPublishRecognitionResult()) return;

                    var savedLog = await PersistRecognitionObservationAsync(face.Reservation!, task, galleryHealth.CoverageRevision, new RecordAccessEventCommand(
                        PersonId: matchedPersonId,
                        UnknownPersonId: null,
                        CameraId: task.CameraName,
                        Similarity: face.Similarity,
                        IsMatch: true,
                        Direction: task.Direction,
                        LivenessVerified: liveness.Verified,
                        LivenessScore: liveness.Score,
                        Category: face.Category,
                        ClipFile: clipFile,
                        EventClassification: knownClass.Classification,
                        VerificationLevel: knownClass.Verification,
                        LivenessEnforced: _livenessEnforce,
                        SnapshotFile: snapshotFile), stoppingToken);
                    if (savedLog == null) continue;

                    BroadcastRecognitionObservation(new AccessLogDto(
                        savedLog.Id,
                        savedLog.TimestampUtc.ToLocalTime(),
                        face.Identity,
                        matchedPerson?.PersonType ??
                            (face.Category == PersonCategory.Normal ? "Person" : face.Category),
                        matchedPerson?.RegistrationNo ?? "",
                        savedLog.CameraId,
                        savedLog.Similarity,
                        savedLog.IsMatch,
                        savedLog.Direction,
                        savedLog.LivenessVerified,
                        savedLog.LivenessScore,
                        savedLog.Decision,
                        savedLog.Category,
                        savedLog.ClipFile,
                        savedLog.PersonId,
                        savedLog.EventClassification,
                        savedLog.VerificationLevel,
                        savedLog.RelatedEventId,
                        savedLog.SnapshotFile
                    ));

                    if (liveness.Score.HasValue && !liveness.Verified)
                    {
                        _logger.LogWarning(
                            "SPOOF SUSPECT: {Name} liveness {Score:F2} at {Camera} - possible photo/screen replay.",
                            face.Identity, liveness.Score.Value, task.CameraName);

                        _alerts.Notify(
                            AlertNotificationService.RuleSpoofAttempt,
                            $"Possible spoof: {face.Identity} at {task.CameraName}",
                            $"A face matching '{face.Identity}' FAILED the liveness check " +
                            $"(score {liveness.Score.Value:F2}, threshold " +
                            $"{_recognition.LivenessThreshold:F2}) at camera " +
                            $"'{task.CameraName}' at {DateTime.Now:yyyy-MM-dd HH:mm:ss}. " +
                            "This pattern matches a printed photo or screen replay. " +
                            "Review the event and evidence clip on the dashboard.");
                    }

                    if (face.Category == PersonCategory.Blacklist)
                    {
                        _logger.LogWarning(
                            "ALERT [BLACKLIST]: {Name} ({Similarity:F2}) at {Camera}",
                            face.Identity, face.Similarity, task.CameraName);

                        _alerts.Notify(
                            AlertNotificationService.RuleBlacklistFace,
                            $"Blacklist face: {face.Identity} at {task.CameraName}",
                            $"Blacklist person '{face.Identity}' recognized at camera " +
                            $"'{task.CameraName}' (similarity {face.Similarity:F2}) at " +
                            $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}. Review the evidence clip " +
                            "on the dashboard before acting.");
                    }
                    else if (face.Category == PersonCategory.Vip)
                    {
                        _logger.LogInformation(
                            "ALERT [VIP]: {Name} ({Similarity:F2}) at {Camera}",
                            face.Identity, face.Similarity, task.CameraName);
                    }
                    else
                    {
                        _logger.LogInformation(
                            "EVENT: {Name} ({Similarity:F2}) at {Camera}",
                            face.Identity, face.Similarity, task.CameraName);
                    }
                }
                else if (face.FireUnknownEvent)
                {
                    string? clipFile = _recognition.ClipOnUnknown
                        ? _clips.Trigger(task.CameraName, "unknown")
                        : null;

                    mat ??= sharedFrame.Mat;

                    string? snapshotFile = null;
                    if (_recognition.SaveUnknownSnapshots && mat != null && !mat.Empty())
                        snapshotFile = SaveSnapshot(mat, face.Face.Box, task.TimestampUtc, task.CameraName);

                    // P2c: one reviewable UnknownPerson record per saved
                    // sighting, stamped onto the access log below - this
                    // lights up the AccessLogs.UnknownPersonId link that
                    // was always in the schema. Best-effort: a database
                    // hiccup must never drop the sighting itself.
                    int? unknownPersonId = null;
                    if (snapshotFile != null)
                    {
                        try
                        {
                            int newId = _database.SaveUnknownPerson(new UnknownPerson
                            {
                                FirstSeenUtc = task.TimestampUtc,
                                LastSeenUtc = task.TimestampUtc,
                                SeenCount = 1,
                                BestSnapshotFile = snapshotFile,
                                CameraId = task.CameraName
                            });
                            if (newId > 0) unknownPersonId = newId;
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex,
                                "Could not create the unknown-person review record; the sighting is still logged.");
                        }
                    }

                    var unknownClass = ClassifyFaceEvent(task, isKnownMatch: false);
                    var liveness = await RunLivenessAsync(task, sharedFrame, face.Face);
                    // Reload/reconfiguration can complete while PAD is awaiting.
                    if (!CanPublishRecognitionResult()) return;

                    var savedLog = await PersistRecognitionObservationAsync(face.Reservation!, task, galleryHealth.CoverageRevision, new RecordAccessEventCommand(
                        PersonId: null,
                        UnknownPersonId: unknownPersonId,
                        CameraId: task.CameraName,
                        Similarity: face.Similarity,
                        IsMatch: false,
                        Direction: task.Direction,
                        LivenessVerified: liveness.Verified,
                        LivenessScore: liveness.Score,
                        Category: "Unknown",
                        ClipFile: clipFile,
                        EventClassification: unknownClass.Classification,
                        VerificationLevel: unknownClass.Verification,
                        SnapshotFile: snapshotFile, CameraRuntimeKey: task.Order.CameraKey), stoppingToken);
                    if (savedLog == null) continue;

                    BroadcastRecognitionObservation(new AccessLogDto(
                        savedLog.Id,
                        savedLog.TimestampUtc.ToLocalTime(),
                        "Unknown",
                        "Unknown",
                        "",
                        savedLog.CameraId,
                        savedLog.Similarity,
                        savedLog.IsMatch,
                        savedLog.Direction,
                        savedLog.LivenessVerified,
                        savedLog.LivenessScore,
                        savedLog.Decision,
                        savedLog.Category,
                        savedLog.ClipFile,
                        null,
                        savedLog.EventClassification,
                        savedLog.VerificationLevel,
                        savedLog.RelatedEventId,
                        savedLog.SnapshotFile
                    ));

                    _logger.LogInformation(
                        "EVENT: Unknown ({Similarity:F2}) at {Camera}",
                        face.Similarity, task.CameraName);
                }
            }

            if (frame.ShouldLog)
            {
                _logger.LogInformation(
                    "[{Camera}] Frame {Frame} | Faces : {Count} | {Labels}",
                    task.CameraName, frame.FrameNumber, faces.Length, frame.LogLabels);
            }

            if (_previewCamera != null &&
                string.Equals(_previewCamera, task.CameraName, StringComparison.Ordinal))
            {
                string windowName = "Face Recognition - " + task.CameraName;

                // Safety: If the user clicked the window's close (X) button, stop showing and pumping the GUI
                // for this camera to prevent OpenCV thread deadlocks/hangs. Only check after we show the window at least once.
                // We throttle this check to once every 2 seconds to allow the OS window manager to fully initialize the window.
                if (_windowShown && DateTime.UtcNow > _nextWindowCheckUtc)
                {
                    _nextWindowCheckUtc = DateTime.UtcNow.AddSeconds(2);
                    try
                    {
                        double visible = Cv2.GetWindowProperty(windowName, WindowPropertyFlags.Visible);
                        if (visible <= 0)
                        {
                            _previewCamera = null;
                            _windowShown = false;
                            TryDestroyWindow(windowName);
                        }
                    }
                    catch
                    {
                        _previewCamera = null;
                        _windowShown = false;
                        TryDestroyWindow(windowName);
                    }
                }

                if (_previewCamera != null)
                {
                    mat ??= sharedFrame.Mat;

                    if (mat != null && !mat.Empty())
                    {
                        // Ownership rule: the shared frame is read-only; overlays go on a clone.
                        using var overlay = mat.Clone();
                        DrawOverlays(overlay, frame.Faces);
                        Cv2.ImShow(windowName, overlay);
                        _windowShown = true;
                        Cv2.WaitKey(1);
                    }
                }
            }
        }
        finally
        {
            foreach (var reserved in frame.Faces.Where(f => f.Reservation != null))
                if (!_pendingObservations.ContainsKey(reserved.Reservation!.Id))
                    _stabilizer.ReleaseEvent(reserved.Reservation, invalidateEvidence: !CanPublishRecognitionResult());
            // The shared frame Mat is disposed by its `using` owner above (DecodedFrame).
        }
    }

    private static string FormatGlyphVotes(
        IReadOnlyList<PlateGlyphPositionVote> votes)
    {
        if (votes.Count == 0)
            return "no O/Q positions";

        return string.Join(
            "; ",
            votes.Select(vote =>
                $"index {vote.CharacterIndex}: Q {vote.QVotes}/{vote.SampleCount} " +
                $"({vote.QVoteRatio:P0}), avg {vote.AverageQStrength:F2}, " +
                $"O {vote.OVotes}, unavailable {vote.UnavailableVotes}"));
    }

    /// <summary>
    /// ANPR branch: detect + read plates in this frame, apply a per-
    /// camera cooldown (a parked car should not fire ten events a
    /// minute), check the plate watchlist, persist a PlateEvent, and
    /// alert + clip on a Blacklist hit - mirroring the face pipeline's
    /// event shape so the eventual dashboard reuses the same patterns.
    /// U19 requires multi-frame temporal consensus before persistence,
    /// watchlist evaluation, evidence capture or notification.
    /// </summary>
    private async Task ProcessPlateAsync(
        CameraFrameTask task, IAnprEngine anpr, CancellationToken stoppingToken)
    {
        await Task.CompletedTask;
        if (!_cameraPipelines.TryGetValue(task.RuntimeKey, out var session) ||
            session.Generation != task.PipelineGeneration)
            return;
        var state = session.Anpr;

        using var mat = Cv2.ImDecode(task.FrameBytes, ImreadModes.Color);

        if (mat.Empty())
            return;

        ResolvedAnprCameraRoi? resolvedRoi = AnprCameraRoiResolver.Resolve(
            task.CameraId,
            task.CameraName,
            _recognition.AnprCameraRoiById,
            _recognition.AnprCameraRoi);
        AnprFrameAnalysis analysis;

        try
        {
            analysis = anpr.AnalyzeDetailed(
                mat,
                resolvedRoi?.ToDetectionRoi());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[{Camera}] ANPR analysis failed for a frame.", task.CameraName);
            return;
        }

        List<PlateResult> plates = analysis.Plates;
        var now = task.TimestampUtc;
        // Directory IO is preparation, not admission. A restart/cancel during it
        // must be observed before any confirmation/cooldown/track mutation.
        RegisteredVehicle[]? vehicles = null;
        PlateWatchEntry[]? watchEntries = null;
        bool directoryAvailable = true;
        bool directoryPrepared = false;
        bool shadowAvailable = anpr.IsShadowAvailable;
        var shadowReads = new Dictionary<PlateResult, PlateShadowRead>(ReferenceEqualityComparer.Instance);
        var diagnosticPlate = plates.OrderByDescending(p => p.Score).ThenByDescending(p => p.Box.Width * p.Box.Height).FirstOrDefault();
        var primaryPlate = plates.Where(p => p.Text.Length >= _recognition.PlateMinReadLength)
            .OrderByDescending(p => p.ReadConfidence).ThenByDescending(p => p.Score).FirstOrDefault();

        bool CanAdmit()
        {
            if (stoppingToken.IsCancellationRequested || session.Cancellation.IsCancellationRequested)
            { state.Cancelled++; return false; }
            if (state.Retired || !IsCurrentPipelineFrame(task))
            { state.WrongEpoch++; return false; }
            if (task.Order.Sequence <= state.LastSequence || now < state.LastCaptureUtc)
            { state.StaleOrDuplicate++; return false; }
            return true;
        }

        // Prepare secondary OCR outside the camera lock. Recheck the latest state
        // after every preparation: another frame may complete first. Read-only
        // hints never consume cadence, samples, or an event. At most two crops
        // can be prepared for this frame; the existing policy chooses consumption.
        while (true)
        {
            PlateResult? prepare = null;
            bool prepareDirectory;
            lock (state.Sync)
            {
                if (!CanAdmit()) return;
                bool potentiallyConfirmed = plates.Count > 0 && state._plateConsensus.AnyScopeCanReachMinimumSamples(
                    now, _recognition.PlateConsensusMinimumSamples, _recognition.PlateConsensusWindowSeconds);
                prepareDirectory = !directoryPrepared && potentiallyConfirmed;
                if (shadowAvailable)
                {
                    if (diagnosticPlate != null && !shadowReads.ContainsKey(diagnosticPlate) &&
                        _recognition.AnprPaddleShadowEveryCropDiagnosticsEnabled &&
                        state._shadowCropGate.CanPass(task.CameraName, now, _recognition.AnprPaddleShadowDiagnosticIntervalSeconds))
                        prepare = diagnosticPlate;
                    if (prepare == null && primaryPlate != null && !shadowReads.ContainsKey(primaryPlate) &&
                        _recognition.AnprPaddlePromotionEnabled)
                    {
                        var box = primaryPlate.Box;
                        string scope = state._plateSpatialScopes.Resolve(task.CameraName, box.X, box.Y, box.Width, box.Height,
                            mat.Width, mat.Height, now, previewOnly: true).ScopeKey;
                        // Two different crop selections may shift spatial association
                        // during the admitted pass. Prepare conservatively in that case.
                        bool sameCrop = ReferenceEquals(primaryPlate, diagnosticPlate);
                        if ((!sameCrop && potentiallyConfirmed) ||
                            (sameCrop && state._plateConsensus.CanReachMinimumSamples(scope, now,
                                _recognition.PlateConsensusMinimumSamples, _recognition.PlateConsensusWindowSeconds) &&
                             state._paddlePromotion.CanBeginEvaluation(scope, now, _recognition.AnprPaddlePromotionEvaluationIntervalSeconds)))
                            prepare = primaryPlate;
                    }
                }
                if (prepare == null && !prepareDirectory)
                {
                    state.LastSequence = task.Order.Sequence;
                    state.LastCaptureUtc = now;
                    state.Admitted++;
                    ApplyAdmittedPlateResult(task, mat, analysis, resolvedRoi, state, now,
                        shadowReads, vehicles, watchEntries, directoryAvailable, shadowAvailable);
                    return;
                }
            }
            if (prepareDirectory)
            {
                try
                {
                    vehicles = _database.GetRegisteredVehicles().ToArray();
                    watchEntries = _database.GetPlateWatchEntries().ToArray();
                }
                catch (Exception ex)
                {
                    directoryAvailable = false;
                    _logger.LogWarning(ex, "ANPR identity directory unavailable; preserving consensus text.");
                }
                directoryPrepared = true;
                continue;
            }
            try { shadowReads.Add(prepare!, anpr.ReadShadow(mat, prepare!)); }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[{Camera}] ANPR shadow analysis failed for a frame.", task.CameraName);
                return;
            }
        }

    }

    // Caller owns state.Sync. No model inference or directory loading here.
    private void ApplyAdmittedPlateResult(
        CameraFrameTask task, Mat mat, AnprFrameAnalysis analysis, ResolvedAnprCameraRoi? resolvedRoi,
        AnprCameraState state, DateTime now, IReadOnlyDictionary<PlateResult, PlateShadowRead> shadowReads,
        RegisteredVehicle[]? vehicles, PlateWatchEntry[]? watchEntries, bool directoryAvailable, bool shadowAvailable)
    {
        List<PlateResult> plates = analysis.Plates;
        PlateIdentityResolution ResolvePlateIdentity(string raw, DateTime utc) => directoryAvailable
            ? PlateIdentityResolver.Resolve(raw, vehicles, watchEntries, utc)
            : PlateIdentityResolution.Unchanged(PlateWatchRules.Normalize(raw), "authoritative-directory-unavailable");

        var _anprRoiLogged = state._anprRoiLogged;
        var _candidateRejectGate = state._candidateRejectGate;
        var _shadowCropGate = state._shadowCropGate;
        var _plateSpatialScopes = state._plateSpatialScopes;
        var _plateConsensus = state._plateConsensus;
        var _plateGlyphVotes = state._plateGlyphVotes;
        var _plateTrack = state._plateTrack;
        var _plateGate = state._plateGate;
        var _paddlePromotion = state._paddlePromotion;
        var _anprDatasetAdmission = state._anprDatasetAdmission;

        if (resolvedRoi != null)
        {
            PlateDetectionRoiPlan roiPlan = analysis.DetectionRoi;
            string descriptor = string.Join(
                "|",
                resolvedRoi.MatchKey,
                roiPlan.Applied,
                roiPlan.PixelRect.X,
                roiPlan.PixelRect.Y,
                roiPlan.PixelRect.Width,
                roiPlan.PixelRect.Height,
                roiPlan.DetectionWidth,
                roiPlan.DetectionHeight,
                roiPlan.ConfidenceThreshold?.ToString("0.00") ?? "global",
                roiPlan.Detail);

            if (_anprRoiLogged.TryAdd(task.CameraName, descriptor))
            {
                if (roiPlan.Applied)
                {
                    string? overlayFile = _recognition.AnprRoiSaveOverlay
                        ? SaveAnprRoiOverlay(
                            mat,
                            roiPlan.PixelRect,
                            task.CameraName,
                            resolvedRoi.MatchKey,
                            now)
                        : null;

                    _logger.LogInformation(
                        "ANPR ROI ACTIVE: camera={Camera}; key={Key}; normalized=({X:F3},{Y:F3},{W:F3},{H:F3}); pixels={Width}x{Height}@{PixelX},{PixelY}; detectorInput={DetectionWidth}x{DetectionHeight}; zoom={Zoom:F2}; detectorThreshold={Threshold}; overlayFile={Overlay}; only this region reaches LPD-YuNet.",
                        task.CameraName,
                        resolvedRoi.MatchKey,
                        resolvedRoi.Region.X,
                        resolvedRoi.Region.Y,
                        resolvedRoi.Region.W,
                        resolvedRoi.Region.H,
                        roiPlan.PixelRect.Width,
                        roiPlan.PixelRect.Height,
                        roiPlan.PixelRect.X,
                        roiPlan.PixelRect.Y,
                        roiPlan.DetectionWidth,
                        roiPlan.DetectionHeight,
                        resolvedRoi.Region.Zoom,
                        roiPlan.ConfidenceThreshold?.ToString("0.00") ?? "global",
                        overlayFile ?? "not-saved");
                }
                else
                {
                    _logger.LogWarning(
                        "ANPR ROI INVALID: camera={Camera}; key={Key}; detail={Detail}; safe full-frame fallback is active.",
                        task.CameraName,
                        resolvedRoi.MatchKey,
                        roiPlan.Detail);
                }
            }
        }

        PlateCandidateDiagnostic? rejectedCandidate = analysis.RejectedCandidates
            .OrderByDescending(candidate => candidate.Score)
            .ThenByDescending(candidate => candidate.Box.Width * candidate.Box.Height)
            .FirstOrDefault();

        if (rejectedCandidate != null &&
            _candidateRejectGate.TryPass(
                task.CameraName,
                now,
                _recognition.AnprCandidateRejectedOverlayIntervalSeconds))
        {
            string? overlayFile = _recognition.AnprCandidateSaveRejectedOverlays
                ? SaveRejectedCandidateOverlay(
                    mat,
                    rejectedCandidate,
                    task.CameraName,
                    now)
                : null;

            PlateCandidateIntegrityDecision integrity = rejectedCandidate.Integrity;
            _logger.LogInformation(
                "ANPR CANDIDATE REJECTED: camera={Camera}; reason={Reason}; box={Width}x{Height}@{X},{Y}; detector={Detector:F2}; frameArea={FrameArea:P1}; widthRatio={WidthRatio:F3}; heightRatio={HeightRatio:F3}; aspect={Aspect:F2}; centerY={CenterY:F3}; quadFill={QuadFill:F3}; detail={Detail}; overlayFile={Overlay}; OCR skipped.",
                task.CameraName,
                integrity.Reason,
                integrity.Box.Width,
                integrity.Box.Height,
                integrity.Box.X,
                integrity.Box.Y,
                rejectedCandidate.Score,
                integrity.FrameAreaRatio,
                integrity.WidthRatio,
                integrity.HeightRatio,
                integrity.AspectRatio,
                integrity.CenterYRatio,
                integrity.QuadToBoxAreaRatio,
                integrity.Detail,
                overlayFile ?? "not-saved");
        }

        PlateResult? best = plates
            .Where(p => p.Text.Length >= _recognition.PlateMinReadLength)
            .OrderByDescending(p => p.ReadConfidence)
            .ThenByDescending(p => p.Score)
            .FirstOrDefault();

        // U20.1.1: inspect a real detector crop even when production CRNN
        // text is blank/short/low-confidence. This path is rate-limited per
        // camera, writes diagnostics only and never feeds U19 consensus,
        // watchlists, canonical tracking, evidence or the operational DB.
        PlateResult? shadowDiagnosticPlate = plates
            .OrderByDescending(p => p.Score)
            .ThenByDescending(p => p.Box.Width * p.Box.Height)
            .FirstOrDefault();
        PlateSpatialTrackScope? shadowSpatialTrack = shadowDiagnosticPlate == null
            ? null
            : _plateSpatialScopes.Resolve(
                task.CameraName,
                shadowDiagnosticPlate.Box.X,
                shadowDiagnosticPlate.Box.Y,
                shadowDiagnosticPlate.Box.Width,
                shadowDiagnosticPlate.Box.Height,
                mat.Width,
                mat.Height,
                now);
        foreach (string retired in _plateSpatialScopes.DrainRetiredScopes(task.CameraName))
            state.RetireScope(retired);
        string shadowPromotionScope =
            shadowSpatialTrack?.ScopeKey ?? task.CameraName;
        PlateShadowRead? shadowDiagnosticRead = null;
        PlatePaddleEvidenceAssessment? shadowEvidenceAssessment = null;
        PlatePaddlePromotionDecision earlyPromotion =
            PlatePaddlePromotionDecision.None(
                PlateOperationalFormatValidator.IsPlausible(
                    best?.Text,
                    _recognition.AnprOperationalPlateMinimumLength,
                    _recognition.AnprOperationalPlateMaximumLength));
        bool paddleConsensusInjected = false;
        string? originalPrimaryBeforePaddle = null;
        PlateShadowRead? injectedOperationalShadowRead = null;

        if (shadowDiagnosticPlate != null &&
            shadowAvailable &&
            _recognition.AnprPaddleShadowEveryCropDiagnosticsEnabled &&
            _shadowCropGate.TryPass(
                task.CameraName,
                now,
                _recognition.AnprPaddleShadowDiagnosticIntervalSeconds))
        {
            shadowDiagnosticRead = shadowReads[shadowDiagnosticPlate];
            AnprShadowCropQuality quality = AnprShadowCropDiagnostics.Measure(
                mat, shadowDiagnosticPlate);

            string primaryDirect = PlateWatchRules.Normalize(
                shadowDiagnosticPlate.DirectText);
            string primaryLines = string.Join(
                "|",
                shadowDiagnosticPlate.Lines
                    .Select(PlateWatchRules.Normalize)
                    .Where(text => !string.IsNullOrWhiteSpace(text)));
            string primaryChosen = PlateWatchRules.Normalize(
                shadowDiagnosticPlate.Text);
            string shadowText = PlateWatchRules.Normalize(
                shadowDiagnosticRead.Text);

            AnprDatasetAdmissionDecision datasetAdmission =
                _anprDatasetAdmission.Evaluate(
                    shadowPromotionScope,
                    shadowDiagnosticPlate.Score,
                    quality.Width,
                    quality.Height,
                    quality.MeanBrightness,
                    quality.Sharpness,
                    primaryChosen,
                    shadowText,
                    shadowDiagnosticRead.Confidence,
                    now,
                    _recognition.AnprOperationalPlateMinimumLength,
                    _recognition.AnprOperationalPlateMaximumLength);

            string? cropFile = null;
            if (datasetAdmission.AdmitToDataset &&
                _recognition.AnprPaddleShadowSaveDiagnosticCrops)
            {
                cropFile = SaveShadowDiagnosticCrop(
                    mat,
                    shadowDiagnosticPlate,
                    task.CameraName,
                    now,
                    primaryChosen,
                    shadowText);
            }

            _logger.LogInformation(
                "ANPR CROP SHADOW: camera={Camera}; spatialTrack={SpatialTrack}; crop={Width}x{Height}; detector={Detector:F2}; brightness={Brightness:F1}; sharpness={Sharpness:F1}; primaryDirect='{PrimaryDirect}'; primaryLines='{PrimaryLines}'; primaryChosen='{PrimaryChosen}' ({PrimaryConfidence:F2}); shadow='{Shadow}' ({ShadowConfidence:F2}, {Latency:F1}ms); status={Status}; ensemble={Ensemble}; dataset={DatasetDecision}; datasetReason={DatasetReason}; cropFile={CropFile}; operational decision unchanged.",
                task.CameraName,
                shadowPromotionScope,
                quality.Width,
                quality.Height,
                shadowDiagnosticPlate.Score,
                quality.MeanBrightness,
                quality.Sharpness,
                primaryDirect,
                primaryLines,
                primaryChosen,
                shadowDiagnosticPlate.ReadConfidence,
                shadowText,
                shadowDiagnosticRead.Confidence,
                shadowDiagnosticRead.LatencyMs,
                shadowDiagnosticRead.Status,
                shadowDiagnosticRead.Detail ?? "none",
                datasetAdmission.AdmitToDataset ? "Admitted" : "Suppressed",
                datasetAdmission.Reason,
                cropFile ?? "not-saved");

            if (datasetAdmission.AdmitToDataset)
            {
                _shadowAudit.WriteCrop(new AnprShadowCropAuditRecord(
                    now,
                    task.CameraName,
                    shadowDiagnosticPlate.Score,
                    quality.Width,
                    quality.Height,
                    quality.MeanBrightness,
                    quality.Sharpness,
                    primaryDirect,
                    primaryLines,
                    primaryChosen,
                    shadowDiagnosticPlate.ReadConfidence,
                    shadowDiagnosticRead.ModelName,
                    shadowText,
                    shadowDiagnosticRead.Confidence,
                    shadowDiagnosticRead.LatencyMs,
                    shadowDiagnosticRead.Status.ToString(),
                    shadowDiagnosticRead.Detail,
                    cropFile));
            }
            else if (_candidateRejectGate.TryPass(
                $"{shadowPromotionScope}|dataset-suppressed",
                now,
                5.0))
            {
                _logger.LogInformation(
                    "ANPR DATASET CROP SUPPRESSED: camera={Camera}; spatialTrack={SpatialTrack}; reason={Reason}; crop={Width}x{Height}; detector={Detector:F2}; sharpness={Sharpness:F1}; diagnostic review queue unchanged; operational OCR/promotion continues.",
                    task.CameraName,
                    shadowPromotionScope,
                    datasetAdmission.Reason,
                    quality.Width,
                    quality.Height,
                    shadowDiagnosticPlate.Score,
                    quality.Sharpness);
            }

            if (_recognition.AnprPaddlePromotionEnabled)
            {
                shadowEvidenceAssessment =
                    PlatePaddlePromotionGate.AssessEvidence(
                        shadowDiagnosticRead,
                        _recognition.AnprPaddlePromotionMinimumVariantVotes,
                        _recognition.AnprPaddlePromotionMinimumConfidence,
                        _recognition.AnprOperationalPlateMinimumLength,
                        _recognition.AnprOperationalPlateMaximumLength);

                earlyPromotion = _paddlePromotion.Observe(
                    shadowPromotionScope,
                    primaryChosen,
                    shadowDiagnosticRead,
                    now,
                    _recognition.AnprPaddlePromotionMinimumVariantVotes,
                    _recognition.AnprPaddlePromotionMinimumConfidence,
                    _recognition.AnprPaddlePromotionMinimumFrameConfirmations,
                    _recognition.AnprPaddlePromotionObservationWindowSeconds,
                    _recognition.AnprOperationalPlateMinimumLength,
                    _recognition.AnprOperationalPlateMaximumLength);

                if (!shadowEvidenceAssessment.IsStrong &&
                    earlyPromotion.Status == PlatePaddlePromotionStatus.None &&
                    _candidateRejectGate.TryPass(
                        $"{task.CameraName}|ppocr-promotion-evidence",
                        now,
                        2.0))
                {
                    _logger.LogInformation(
                        "ANPR PP-OCR PROMOTION EVIDENCE REJECTED: camera={Camera}; spatialTrack={SpatialTrack}; shadow={Shadow}; confidence={Confidence:F2}; variants={Votes}; reason={Reason}; no operational decision emitted.",
                        task.CameraName,
                        shadowPromotionScope,
                        shadowEvidenceAssessment.NormalizedPlate.Length == 0
                            ? "blank"
                            : shadowEvidenceAssessment.NormalizedPlate,
                        shadowEvidenceAssessment.Confidence,
                        shadowEvidenceAssessment.VariantVotes,
                        shadowEvidenceAssessment.Reason);
                }
            }
        }

        if (_recognition.AnprPaddlePromotionEnabled &&
            earlyPromotion.Status == PlatePaddlePromotionStatus.None)
        {
            earlyPromotion = _paddlePromotion.GetDecision(
                shadowPromotionScope,
                best?.Text,
                now,
                _recognition.AnprPaddlePromotionMinimumFrameConfirmations,
                _recognition.AnprPaddlePromotionObservationWindowSeconds,
                _recognition.AnprOperationalPlateMinimumLength,
                _recognition.AnprOperationalPlateMaximumLength);
        }

        if (earlyPromotion.Status == PlatePaddlePromotionStatus.Pending)
        {
            _paddlePromotion.ObservePresence(shadowPromotionScope);
            _plateGlyphVotes.ObservePresence(shadowPromotionScope, now);
            _ = _plateTrack.ObservePresence(
                shadowPromotionScope,
                now,
                _recognition.PlateTrackLeaveSeconds);

            if (earlyPromotion.IsNewDecision)
            {
                _logger.LogInformation(
                    "ANPR PP-OCR PROMOTION PENDING: camera={Camera}; spatialTrack={SpatialTrack}; primary={Primary}; shadowCandidate={Shadow}; support={Support}/{Required}; avgConfidence={Confidence:F2}; reason={Reason}; no event/watchlist/barrier decision emitted.",
                    task.CameraName,
                    shadowPromotionScope,
                    best?.Text ?? "unusable",
                    earlyPromotion.PlateText ?? "unresolved",
                    earlyPromotion.Support,
                    _recognition.AnprPaddlePromotionMinimumFrameConfirmations,
                    earlyPromotion.AverageConfidence,
                    earlyPromotion.Reason);
            }
            return;
        }

        if (earlyPromotion.Status == PlatePaddlePromotionStatus.Conflict)
        {
            _paddlePromotion.ObservePresence(shadowPromotionScope);
            _plateGlyphVotes.ObservePresence(shadowPromotionScope, now);
            _ = _plateTrack.ObservePresence(
                shadowPromotionScope,
                now,
                _recognition.PlateTrackLeaveSeconds);

            if (earlyPromotion.IsNewDecision)
            {
                _logger.LogWarning(
                    "ANPR REVIEW REQUIRED: camera={Camera}; spatialTrack={SpatialTrack}; strong PP-OCR evidence conflicts ({Reason}); no event/watchlist/barrier decision emitted.",
                    task.CameraName,
                    shadowPromotionScope,
                    earlyPromotion.Reason);
            }
            return;
        }

        if (earlyPromotion.Status == PlatePaddlePromotionStatus.ReviewRequired)
        {
            _paddlePromotion.ObservePresence(shadowPromotionScope);
            _plateGlyphVotes.ObservePresence(shadowPromotionScope, now);
            _ = _plateTrack.ObservePresence(
                shadowPromotionScope,
                now,
                _recognition.PlateTrackLeaveSeconds);

            if (earlyPromotion.IsNewDecision)
            {
                _logger.LogWarning(
                    "ANPR REVIEW REQUIRED: camera={Camera}; spatialTrack={SpatialTrack}; PP-OCR promotion reached terminal review outcome ({Reason}); no event/watchlist/barrier decision emitted.",
                    task.CameraName,
                    shadowPromotionScope,
                    earlyPromotion.Reason);
            }
            return;
        }

        if (earlyPromotion.Status == PlatePaddlePromotionStatus.Expired)
        {
            _paddlePromotion.ObservePresence(shadowPromotionScope);
            _plateGlyphVotes.ObservePresence(shadowPromotionScope, now);
            _ = _plateTrack.ObservePresence(
                shadowPromotionScope,
                now,
                _recognition.PlateTrackLeaveSeconds);

            if (earlyPromotion.IsNewDecision)
            {
                _logger.LogWarning(
                    "ANPR PP-OCR PROMOTION EXPIRED: camera={Camera}; spatialTrack={SpatialTrack}; reason={Reason}; no event/watchlist/barrier decision emitted.",
                    task.CameraName,
                    shadowPromotionScope,
                    earlyPromotion.Reason);
            }
            return;
        }

        if (earlyPromotion.Status == PlatePaddlePromotionStatus.Promoted &&
            shadowDiagnosticPlate != null &&
            shadowDiagnosticRead != null &&
            shadowEvidenceAssessment is { IsStrong: true } &&
            !string.IsNullOrWhiteSpace(earlyPromotion.PlateText) &&
            PlateCanonicalTrackGate.AreEquivalent(
                shadowEvidenceAssessment.NormalizedPlate,
                earlyPromotion.PlateText))
        {
            originalPrimaryBeforePaddle = best?.Text ??
                PlateWatchRules.Normalize(shadowDiagnosticPlate.Text);
            injectedOperationalShadowRead = shadowDiagnosticRead;
            paddleConsensusInjected = true;

            best = shadowDiagnosticPlate with
            {
                DirectText = earlyPromotion.PlateText!,
                Lines = Array.Empty<string>(),
                DirectConfidence = shadowDiagnosticRead.Confidence,
                LineConfidences = Array.Empty<double>()
            };

            if (earlyPromotion.IsNewDecision)
            {
                _logger.LogInformation(
                    "ANPR PP-OCR PROMOTION HOOK ACTIVE: camera={Camera}; spatialTrack={SpatialTrack}; shadow={Shadow}; support={Support} strong frames; confidence={Confidence:F2}; candidate is entering temporal and glyph consensus before any operational event.",
                    task.CameraName,
                    shadowPromotionScope,
                    earlyPromotion.PlateText,
                    earlyPromotion.Support,
                    earlyPromotion.AverageConfidence);
            }
        }
        else if (earlyPromotion.Status == PlatePaddlePromotionStatus.Promoted)
        {
            _paddlePromotion.ObservePresence(shadowPromotionScope);
            _plateGlyphVotes.ObservePresence(shadowPromotionScope, now);
            _ = _plateTrack.ObservePresence(
                shadowPromotionScope,
                now,
                _recognition.PlateTrackLeaveSeconds);
            return;
        }

        if (best == null)
        {
            if (shadowDiagnosticPlate != null)
            {
                // A detector crop is still visible even though CRNN text is
                // unusable. Do not treat that spatial plate track as absent.
                _plateSpatialScopes.ObservePresence(task.CameraName);
                _plateGlyphVotes.ObservePresence(shadowPromotionScope, now);
                _paddlePromotion.ObservePresence(shadowPromotionScope);
                _ = _plateTrack.ObservePresence(
                    shadowPromotionScope,
                    now,
                    _recognition.PlateTrackLeaveSeconds);
                return;
            }

            IReadOnlyList<string> departedScopes =
                _plateSpatialScopes.ObserveNoPlate(
                    task.CameraName,
                    now,
                    _recognition.PlateTrackLeaveSeconds);

            foreach (string departedScope in departedScopes)
                state.RetireScope(departedScope);
            return;
        }

        PlateSpatialTrackScope operationalSpatialTrack =
            paddleConsensusInjected && shadowSpatialTrack != null
                ? shadowSpatialTrack
                : _plateSpatialScopes.Resolve(
                    task.CameraName,
                    best.Box.X,
                    best.Box.Y,
                    best.Box.Width,
                    best.Box.Height,
                    mat.Width,
                    mat.Height,
                    now);
        foreach (string retired in _plateSpatialScopes.DrainRetiredScopes(task.CameraName))
            state.RetireScope(retired);
        string plateScope = operationalSpatialTrack.ScopeKey;

        // R1: reject unreadable text BEFORE any event gate is consumed. A
        // credible detector hit still keeps an existing vehicle track alive.
        if (_recognition.PlateMinReadConfidence > 0 &&
            best.ReadConfidence < _recognition.PlateMinReadConfidence)
        {
            _plateGlyphVotes.ObservePresence(plateScope, now);
            _paddlePromotion.ObservePresence(plateScope);
            _ = _plateTrack.ObservePresence(
                plateScope, now, _recognition.PlateTrackLeaveSeconds);

            _logger.LogDebug(
                "[{Camera}] Plate read '{Text}' below confidence gate " +
                "({Conf:F2} < {Min:F2}) - skipped.",
                task.CameraName, best.Text, best.ReadConfidence,
                _recognition.PlateMinReadConfidence);
            return;
        }

        var consensus = _plateConsensus.Observe(
            plateScope,
            best.Text,
            best.ReadConfidence,
            best.Score,
            now,
            _recognition.PlateConsensusMinimumSamples,
            _recognition.PlateConsensusMinimumSupport,
            _recognition.PlateConsensusMinimumSupportRatio,
            _recognition.PlateConsensusWindowSeconds,
            _recognition.PlateConsensusMaximumEditDistance,
            // U19.3 owns stationary-vehicle suppression across all known
            // OCR confusion variants and until true leave/re-entry.
            duplicateCooldownSeconds: 0);

        if (consensus.Status != PlateConsensusStatus.Accepted ||
            string.IsNullOrWhiteSpace(consensus.PlateText))
        {
            _plateGlyphVotes.ObservePresence(plateScope, now);
            _paddlePromotion.ObservePresence(plateScope);
            PlateTrackPresenceDecision presence = _plateTrack.ObservePresence(
                plateScope,
                now,
                _recognition.PlateTrackLeaveSeconds);

            if (presence.TrackEnded)
            {
                _logger.LogInformation(
                    "ANPR TRACK: canonical plate '{Plate}' left {Camera}; a new visible plate will start a fresh track.",
                    presence.CanonicalPlate ?? "unresolved",
                    task.CameraName);
            }

            if (consensus.Status == PlateConsensusStatus.Unstable)
            {
                _logger.LogDebug(
                    "[{Camera}] ANPR candidate '{Candidate}' remains unstable: {Support}/{Total} support ({Ratio:P0}).",
                    task.CameraName, consensus.PlateText, consensus.Support,
                    consensus.SampleCount, consensus.SupportRatio);
            }
            return;
        }

        string consensusPlate = consensus.PlateText;
        PlateGlyphInspection glyphInspection = PlateGlyphDisambiguator.Inspect(
            mat,
            best,
            consensusPlate);

        PlateGlyphVoteDecision glyphVote = _plateGlyphVotes.Observe(
            plateScope,
            consensusPlate,
            glyphInspection,
            now,
            _recognition.PlateGlyphVoteMinimumSamples,
            _recognition.PlateGlyphVoteMinimumQVotes,
            _recognition.PlateGlyphVoteMinimumQRatio,
            _recognition.PlateGlyphVoteMinimumAverageQStrength);

        if (glyphVote.Status == PlateGlyphVoteStatus.Pending)
        {
            _paddlePromotion.ObservePresence(plateScope);
            _ = _plateTrack.ObservePresence(
                plateScope,
                now,
                _recognition.PlateTrackLeaveSeconds);

            _logger.LogDebug(
                "[{Camera}] ANPR GLYPH VOTE waiting: raw '{RawPlate}', {Samples}/{Minimum} observations; {Votes}.",
                task.CameraName,
                consensusPlate,
                glyphVote.SampleCount,
                _recognition.PlateGlyphVoteMinimumSamples,
                FormatGlyphVotes(glyphVote.PositionVotes));
            return;
        }

        if (glyphVote.Status != PlateGlyphVoteStatus.Final ||
            string.IsNullOrWhiteSpace(glyphVote.ResolvedPlate))
        {
            return;
        }

        string visualPlate = glyphVote.ResolvedPlate;

        if (glyphVote.IsNewDecision && glyphVote.PositionVotes.Count > 0)
        {
            if (glyphVote.TrustedCharacterIndices.Count > 0)
            {
                _logger.LogInformation(
                    "ANPR GLYPH VOTE: raw consensus '{RawPlate}' resolved to '{ResolvedPlate}' after {Samples} observations via {Reason}; {Votes}.",
                    consensusPlate,
                    visualPlate,
                    glyphVote.SampleCount,
                    glyphVote.Reason,
                    FormatGlyphVotes(glyphVote.PositionVotes));
            }
            else
            {
                _logger.LogInformation(
                    "ANPR GLYPH VOTE: raw consensus '{RawPlate}' preserved after {Samples} observations via {Reason}; {Votes}.",
                    consensusPlate,
                    glyphVote.SampleCount,
                    glyphVote.Reason,
                    FormatGlyphVotes(glyphVote.PositionVotes));
            }
        }

        if (paddleConsensusInjected &&
            PlatePaddleAmbiguityGuard.HasPotentialOQAmbiguity(visualPlate))
        {
            PlateIdentityResolution ambiguityIdentity =
                ResolvePlateIdentity(visualPlate, now);

            if (ambiguityIdentity.Status == PlateIdentityResolutionStatus.ExactKnown ||
                ambiguityIdentity.WasResolved)
            {
                visualPlate = ambiguityIdentity.ResolvedPlate;
                earlyPromotion = _paddlePromotion.CompleteConsensus(
                    plateScope,
                    visualPlate,
                    now,
                    _recognition.AnprOperationalPlateMinimumLength,
                    _recognition.AnprOperationalPlateMaximumLength,
                    $"oq-authoritative:{ambiguityIdentity.Source}");

                _logger.LogInformation(
                    "ANPR PP-OCR O/Q FAIL-SAFE: camera={Camera}; ambiguous shadow candidate resolved to authoritative plate '{Resolved}' via {Source}.",
                    task.CameraName,
                    visualPlate,
                    ambiguityIdentity.Source);
            }
            else
            {
                PlatePaddlePromotionDecision reviewOutcome =
                    _paddlePromotion.RequireReview(
                        plateScope,
                        now,
                        $"unresolved-oq-after-glyph:{visualPlate};{glyphVote.Reason}");

                _paddlePromotion.ObservePresence(plateScope);
                _ = _plateTrack.ObservePresence(
                    plateScope,
                    now,
                    _recognition.PlateTrackLeaveSeconds);

                if (reviewOutcome.IsNewDecision)
                {
                    _logger.LogWarning(
                        "ANPR REVIEW REQUIRED: camera={Camera}; PP-OCR candidate '{Plate}' still contains unresolved O/Q ambiguity after multi-frame glyph inspection ({Reason}); no event/watchlist/barrier decision emitted.",
                        task.CameraName,
                        visualPlate,
                        reviewOutcome.Reason);
                }
                return;
            }
        }
        else if (paddleConsensusInjected)
        {
            earlyPromotion = _paddlePromotion.CompleteConsensus(
                plateScope,
                visualPlate,
                now,
                _recognition.AnprOperationalPlateMinimumLength,
                _recognition.AnprOperationalPlateMaximumLength,
                $"glyph-final:{glyphVote.Reason}");
        }

        PlateIdentityResolution prePromotionIdentity =
            ResolvePlateIdentity(visualPlate, now);
        string primaryOperationalPlate = prePromotionIdentity.ResolvedPlate;

        // U20.3: the CRNN candidate reaches this point only after temporal and
        // glyph consensus. Before it can create an operational event, give the
        // strict PP-OCR ensemble a bounded opportunity to confirm or replace
        // it. One frame is never enough; conflicting strong reads fail closed.
        PlateShadowRead? operationalShadowRead =
            injectedOperationalShadowRead;
        PlatePaddlePromotionDecision promotion = paddleConsensusInjected
            ? _paddlePromotion.GetDecision(
                plateScope,
                visualPlate,
                now,
                _recognition.AnprPaddlePromotionMinimumFrameConfirmations,
                _recognition.AnprPaddlePromotionObservationWindowSeconds,
                _recognition.AnprOperationalPlateMinimumLength,
                _recognition.AnprOperationalPlateMaximumLength)
            : PlatePaddlePromotionDecision.None(
                PlateOperationalFormatValidator.IsPlausible(
                    primaryOperationalPlate,
                    _recognition.AnprOperationalPlateMinimumLength,
                    _recognition.AnprOperationalPlateMaximumLength));

        if (!paddleConsensusInjected &&
            _recognition.AnprPaddlePromotionEnabled &&
            shadowAvailable)
        {
            if (_paddlePromotion.TryBeginEvaluation(
                    plateScope,
                    now,
                    _recognition.AnprPaddlePromotionEvaluationIntervalSeconds))
            {
                operationalShadowRead =
                    ReferenceEquals(shadowDiagnosticPlate, best) &&
                    shadowDiagnosticRead != null
                        ? shadowDiagnosticRead
                        : shadowReads[best];

                promotion = _paddlePromotion.Observe(
                    plateScope,
                    primaryOperationalPlate,
                    operationalShadowRead,
                    now,
                    _recognition.AnprPaddlePromotionMinimumVariantVotes,
                    _recognition.AnprPaddlePromotionMinimumConfidence,
                    _recognition.AnprPaddlePromotionMinimumFrameConfirmations,
                    _recognition.AnprPaddlePromotionObservationWindowSeconds,
                    _recognition.AnprOperationalPlateMinimumLength,
                    _recognition.AnprOperationalPlateMaximumLength);
            }
            else
            {
                promotion = _paddlePromotion.GetDecision(
                    plateScope,
                    primaryOperationalPlate,
                    now,
                    _recognition.AnprPaddlePromotionMinimumFrameConfirmations,
                    _recognition.AnprPaddlePromotionObservationWindowSeconds,
                    _recognition.AnprOperationalPlateMinimumLength,
                    _recognition.AnprOperationalPlateMaximumLength);
            }
        }

        if (promotion.Status == PlatePaddlePromotionStatus.Pending)
        {
            _paddlePromotion.ObservePresence(plateScope);
            _ = _plateTrack.ObservePresence(
                plateScope,
                now,
                _recognition.PlateTrackLeaveSeconds);

            if (promotion.IsNewDecision)
            {
                _logger.LogInformation(
                    "ANPR PP-OCR PROMOTION PENDING: camera={Camera}; spatialTrack={SpatialTrack}; primary={Primary}; shadowCandidate={Shadow}; support={Support}/{Required}; avgConfidence={Confidence:F2}; reason={Reason}; no event/watchlist/barrier decision emitted.",
                    task.CameraName,
                    plateScope,
                    primaryOperationalPlate,
                    promotion.PlateText ?? "unresolved",
                    promotion.Support,
                    _recognition.AnprPaddlePromotionMinimumFrameConfirmations,
                    promotion.AverageConfidence,
                    promotion.Reason);
            }
            return;
        }

        if (promotion.Status == PlatePaddlePromotionStatus.Conflict)
        {
            _paddlePromotion.ObservePresence(plateScope);
            _ = _plateTrack.ObservePresence(
                plateScope,
                now,
                _recognition.PlateTrackLeaveSeconds);

            if (promotion.IsNewDecision)
            {
                _logger.LogWarning(
                    "ANPR REVIEW REQUIRED: camera={Camera}; primary={Primary}; strong PP-OCR frames conflict ({Reason}); no event/watchlist/barrier decision emitted.",
                    task.CameraName,
                    primaryOperationalPlate,
                    promotion.Reason);
            }
            return;
        }

        if (promotion.Status == PlatePaddlePromotionStatus.ReviewRequired)
        {
            _paddlePromotion.ObservePresence(plateScope);
            _ = _plateTrack.ObservePresence(
                plateScope,
                now,
                _recognition.PlateTrackLeaveSeconds);

            if (promotion.IsNewDecision)
            {
                _logger.LogWarning(
                    "ANPR REVIEW REQUIRED: camera={Camera}; primary={Primary}; terminal PP-OCR outcome={Reason}; no event/watchlist/barrier decision emitted.",
                    task.CameraName,
                    primaryOperationalPlate,
                    promotion.Reason);
            }
            return;
        }

        if (promotion.Status == PlatePaddlePromotionStatus.Expired)
        {
            _paddlePromotion.ObservePresence(plateScope);
            _ = _plateTrack.ObservePresence(
                plateScope,
                now,
                _recognition.PlateTrackLeaveSeconds);

            if (promotion.IsNewDecision)
            {
                _logger.LogWarning(
                    "ANPR PP-OCR PROMOTION EXPIRED: camera={Camera}; primary={Primary}; reason={Reason}; no event/watchlist/barrier decision emitted.",
                    task.CameraName,
                    primaryOperationalPlate,
                    promotion.Reason);
            }
            return;
        }

        if (!paddleConsensusInjected &&
            promotion.Status == PlatePaddlePromotionStatus.Promoted &&
            !promotion.IsTerminal &&
            !string.IsNullOrWhiteSpace(promotion.PlateText))
        {
            string candidate = promotion.PlateText!;
            if (PlatePaddleAmbiguityGuard.HasPotentialOQAmbiguity(candidate))
            {
                PlateIdentityResolution candidateIdentity =
                    ResolvePlateIdentity(candidate, now);

                if (candidateIdentity.Status == PlateIdentityResolutionStatus.ExactKnown ||
                    candidateIdentity.WasResolved)
                {
                    visualPlate = candidateIdentity.ResolvedPlate;
                    promotion = _paddlePromotion.CompleteConsensus(
                        plateScope,
                        visualPlate,
                        now,
                        _recognition.AnprOperationalPlateMinimumLength,
                        _recognition.AnprOperationalPlateMaximumLength,
                        $"post-consensus-oq-authoritative:{candidateIdentity.Source}");
                }
                else
                {
                    promotion = _paddlePromotion.RequireReview(
                        plateScope,
                        now,
                        $"post-consensus-unresolved-oq:{candidate}");
                }
            }
            else
            {
                visualPlate = candidate;
                promotion = _paddlePromotion.CompleteConsensus(
                    plateScope,
                    visualPlate,
                    now,
                    _recognition.AnprOperationalPlateMinimumLength,
                    _recognition.AnprOperationalPlateMaximumLength,
                    "post-consensus-strong-shadow");
            }

            if (promotion.Status == PlatePaddlePromotionStatus.ReviewRequired)
            {
                if (promotion.IsNewDecision)
                {
                    _logger.LogWarning(
                        "ANPR REVIEW REQUIRED: camera={Camera}; PP-OCR candidate '{Candidate}' reached post-consensus ambiguity without authoritative resolution ({Reason}); no event/watchlist/barrier decision emitted.",
                        task.CameraName,
                        candidate,
                        promotion.Reason);
                }
                return;
            }
        }

        bool paddlePromoted =
            promotion.Status == PlatePaddlePromotionStatus.Promoted &&
            promotion.IsTerminal &&
            !string.IsNullOrWhiteSpace(promotion.PlateText);

        if (paddlePromoted)
        {
            string previous = primaryOperationalPlate;
            if (!paddleConsensusInjected)
                visualPlate = promotion.PlateText!;

            bool shouldLogPromotion = paddleConsensusInjected
                ? _candidateRejectGate.TryPass(
                    $"{task.CameraName}|ppocr-promoted-final",
                    now,
                    30.0)
                : promotion.IsNewDecision;

            if (shouldLogPromotion)
            {
                _logger.LogInformation(
                    "ANPR PP-OCR PROMOTED: camera={Camera}; primary={Primary}; rawShadow={RawShadow}; operational={Promoted}; support={Support} strong frames; avgConfidence={Confidence:F2}; reason={Reason}; hook={Hook}.",
                    task.CameraName,
                    previous,
                    promotion.PlateText,
                    visualPlate,
                    promotion.Support,
                    promotion.AverageConfidence,
                    promotion.Reason,
                    paddleConsensusInjected ? "pre-consensus" : "post-consensus");
            }
        }
        else if (_recognition.AnprRejectStructurallyInvalidOperationalPlate &&
            !PlateOperationalFormatValidator.IsPlausible(
                primaryOperationalPlate,
                _recognition.AnprOperationalPlateMinimumLength,
                _recognition.AnprOperationalPlateMaximumLength))
        {
            _paddlePromotion.ObservePresence(plateScope);
            _ = _plateTrack.ObservePresence(
                plateScope,
                now,
                _recognition.PlateTrackLeaveSeconds);

            if (_candidateRejectGate.TryPass(
                    $"{task.CameraName}|operational-review",
                    now,
                    2.0))
            {
                _logger.LogWarning(
                    "ANPR REVIEW REQUIRED: camera={Camera}; primary candidate '{Primary}' is structurally invalid and no strict PP-OCR promotion is available; no event/watchlist/barrier decision emitted.",
                    task.CameraName,
                    primaryOperationalPlate);
            }
            return;
        }

        PlateIdentityResolution identity = paddlePromoted
            ? ResolvePlateIdentity(visualPlate, now)
            : prePromotionIdentity;
        if (!paddlePromoted)
            visualPlate = primaryOperationalPlate;
        string acceptedPlate = identity.ResolvedPlate;

        if (identity.WasResolved)
        {
            _logger.LogInformation(
                "ANPR IDENTITY: raw consensus '{RawPlate}' resolved to authoritative plate '{ResolvedPlate}' via {Source} ({Reason}).",
                identity.RawPlate, identity.ResolvedPlate, identity.Source, identity.Reason);
        }
        else if (identity.Status == PlateIdentityResolutionStatus.Ambiguous)
        {
            _logger.LogWarning(
                "ANPR IDENTITY AMBIGUOUS: raw consensus '{RawPlate}' has multiple authoritative candidates [{Candidates}]; preserving raw OCR text.",
                identity.RawPlate, string.Join(", ", identity.Candidates));
        }

        int[] trustedIndices = paddlePromoted
            ? Enumerable.Range(0, acceptedPlate.Length).ToArray()
            : glyphVote.TrustedCharacterIndices.ToArray();

        PlateCanonicalTrackDecision track = _plateTrack.ObserveCandidate(
            plateScope,
            acceptedPlate,
            now,
            trustedIndices,
            identity.WasResolved, deferCommit: true);

        if (track.Status == PlateCanonicalTrackStatus.Pending)
        {
            _logger.LogDebug(
                "[{Camera}] ANPR TRACK candidate '{Candidate}' is waiting for canonical stability: {Reason} ({Count} consensus observation(s)).",
                task.CameraName, acceptedPlate, track.Reason, track.ObservationCount);
            return;
        }

        if (track.Status == PlateCanonicalTrackStatus.SuppressedActiveTrack)
        {
            _logger.LogDebug(
                "[{Camera}] ANPR TRACK suppressed '{Candidate}' as active canonical plate '{Canonical}'.",
                task.CameraName, acceptedPlate, track.CanonicalPlate);
            return;
        }

        if (track.Status != PlateCanonicalTrackStatus.AcceptedNewTrack ||
            string.IsNullOrWhiteSpace(track.CanonicalPlate))
        {
            return;
        }

        acceptedPlate = track.CanonicalPlate;

        _logger.LogInformation(
            "ANPR TRACK: canonical plate '{Plate}' locked at {Camera} from candidate '{Candidate}'; duplicate variants remain suppressed until {LeaveSeconds:F0}s of plate absence.",
            acceptedPlate, task.CameraName, track.RawCandidate,
            _recognition.PlateTrackLeaveSeconds);

        // The canonical track owns same-vehicle suppression. Keep only the
        // short per-camera floor so a genuinely different vehicle can follow.
        if (!_plateGate.Pass(
                plateScope, acceptedPlate, now,
                cooldownSeconds: 0,
                floorSeconds: _recognition.PlateSameCameraFloorSeconds, commit: false))
        {
            _plateTrack.Release(plateScope, track.ReservationId);
            return;
        }

        if (!TryReservePlateCapacity(task.RuntimeKey, track.ReservationId))
        {
            _plateTrack.Release(plateScope, track.ReservationId);
            return;
        }

        try
        {
            // U20.3 audit: reuse the promotion read rather than running the six
            // preprocessing variants again after the event decision.
            PlateShadowRead? shadow = operationalShadowRead ??
                (ReferenceEquals(shadowDiagnosticPlate, best)
                    ? shadowDiagnosticRead
                    : null);
            if (shadow is { IsAvailable: true })
            {
                string primaryRaw = PlateWatchRules.Normalize(
                    originalPrimaryBeforePaddle ?? best.Text);
                string shadowText = PlateWatchRules.Normalize(shadow.Text);
                bool rawAgreement = string.Equals(
                    primaryRaw, shadowText, StringComparison.OrdinalIgnoreCase);
                bool canonicalAgreement = string.Equals(
                    acceptedPlate, shadowText, StringComparison.OrdinalIgnoreCase);
                string operationalSource = paddlePromoted
                    ? (paddleConsensusInjected
                        ? "ppocr-preconsensus-promoted-glyph-safe"
                        : "ppocr-postconsensus-promoted")
                    : "crnn-retained";

                _logger.LogInformation(
                    "ANPR SHADOW: model={Model} primaryRaw={PrimaryRaw} ({PrimaryConfidence:F2}) consensus={Consensus} canonical={Canonical}; shadow={Shadow} ({ShadowConfidence:F2}, {Latency:F1}ms); rawAgreement={RawAgreement}; canonicalAgreement={CanonicalAgreement}; ensemble={Ensemble}; operationalSource={OperationalSource}.",
                    shadow.ModelName,
                    primaryRaw,
                    best.ReadConfidence,
                    consensusPlate,
                    acceptedPlate,
                    shadowText,
                    shadow.Confidence,
                    shadow.LatencyMs,
                    rawAgreement,
                    canonicalAgreement,
                    shadow.Detail ?? "none",
                    operationalSource);

                _shadowAudit.Write(new AnprShadowAuditRecord(
                    now,
                    task.CameraName,
                    primaryRaw,
                    best.ReadConfidence,
                    consensusPlate,
                    acceptedPlate,
                    shadow.ModelName,
                    shadowText,
                    shadow.Confidence,
                    shadow.LatencyMs,
                    rawAgreement,
                    canonicalAgreement,
                    shadow.Status.ToString(),
                    $"{shadow.Detail}; operationalSource={operationalSource}"));
            }

            _logger.LogInformation(
                "ANPR CONSENSUS: raw {RawPlate} accepted as {Plate} at {Camera} with {Support} supporting reads ({Ratio:P0}).",
                consensusPlate, acceptedPlate, task.CameraName,
                consensus.Support, consensus.SupportRatio);

            // Save evidence only for a consensus-verified event. Raw candidates
            // remain diagnostic log data and no longer flood Data\plates.
            string? cropFile = _recognition.SavePlateCrops
                ? SavePlateCrop(mat, best, task.CameraName, now, acceptedPlate) : null;
            string cropStatus = !_recognition.SavePlateCrops ? "Disabled" : cropFile == null ? "Unavailable" : "Available";

            var lookup = _plateWatchlist.Lookup(acceptedPlate);
            string category = lookup.Category;
            // Watchlist category drives security alerts, never a formal access decision.

            string? clipFile = category == PersonCategory.Blacklist && _recognition.ClipOnPlateBlacklist
                ? _clips.Trigger(task.CameraName, "plate-blacklist")
                : null;

            string? message = category == PersonCategory.Blacklist
                ? $"Blacklist plate hit at camera '{CampusGuard.Core.Application.Activity.ActivityDevices.DisplayName(task.CameraName)}': read '{acceptedPlate}'" +
                    (lookup.IsFuzzyMatch ? $" fuzzy-matched to watchlist '{lookup.MatchedPlate}' (edit distance {lookup.EditDistance})" : "") +
                    $", score {best.Score:F2}, observed at {now:O}. Verify evidence before acting."
                : null;
            var observation = new PlateObservation(track.ReservationId, now, acceptedPlate, task.CameraName,
                best.Score, category, task.Direction, clipFile, message) { CropFile = cropFile, CropStatus = cropStatus };
            var pending = new PendingPlateObservation(observation, state, plateScope, task.RuntimeKey,
                task.PipelineGeneration, message == null ? null :
                    $"Blacklist plate: {(lookup.IsFuzzyMatch ? lookup.MatchedPlate : acceptedPlate)} at {task.CameraName}");
            _pendingPlateObservations[observation.ObservationId] = pending;
            AttemptPlateObservation(pending, _recognitionClock.GetUtcNow().UtcDateTime);
        }
        catch
        {
            ReleasePlateCapacity(track.ReservationId);
            _plateTrack.Release(plateScope, track.ReservationId);
            throw;
        }
    }

    private FaceRecognitionResult TryMatch(
        byte[] frameBytes, DecodedFrame frame, CoreFaceDetection face, IFaceAligner aligner)
    {
        if (!_embedder.IsAvailable)
            return FaceRecognitionResult.Unavailable(RecognitionFailure.ModelUnavailable);
        if (_galleryLoadFailed || !_gallery.Health.CanMatch)
            return FaceRecognitionResult.Unavailable(RecognitionFailure.GalleryUnavailable);

        RecognitionFailure stage = RecognitionFailure.AlignmentFailed;
        try
        {
            // PERF-1: align from the shared decoded frame (full resolution,
            // read-only) instead of decoding the JPEG again for every face.
            byte[] aligned = aligner is IDecodedFrameFaceAligner frameAligner && frame.Mat is { } decoded
                ? frameAligner.AlignAndCrop(decoded, face)
                : aligner.AlignAndCrop(frameBytes, face);
            if (aligned == null || aligned.Length == 0)
                return FaceRecognitionResult.Unavailable(stage);

            // REC-1 R3: measured once; also when only the offline probe wants it,
            // or track fusion (R4) needs it for the frame's weight.
            bool keepEmbedding = _evaluationProbe != null || _recognition.TrackFusionEnabled;
            double? sharpness = _recognition.MinAlignedSharpness > 0 || keepEmbedding
                ? AlignedSharpness(aligned) : null;
            if (_recognition.MinAlignedSharpness > 0 && sharpness < _recognition.MinAlignedSharpness)
                return new(RecognitionOutcome.QualityRejected, Sharpness: sharpness);

            stage = RecognitionFailure.EmbeddingFailed;
            float[]? embedding = _embedder.GetEmbedding(aligned);
            if (!FaceEmbeddingValidation.IsValid(embedding, _embedder.EmbeddingDimensions))
                return FaceRecognitionResult.Unavailable(RecognitionFailure.InvalidEmbedding);

            stage = RecognitionFailure.GalleryFailed;
            var match = _gallery.Match(embedding!);
            if (_galleryLoadFailed || !_gallery.Health.CanMatch)
                return FaceRecognitionResult.Unavailable(RecognitionFailure.GalleryUnavailable);
            if (!IsValidMatch(match))
                return FaceRecognitionResult.Unavailable(RecognitionFailure.InvalidMatch);

            float[]? probeEmbedding = keepEmbedding ? embedding : null;
            if (match.CoverageIncomplete || _gallery.Health.HasCoverageGap)
                return new(RecognitionOutcome.CoverageReview, match.AsCoverageReview(), Embedding: probeEmbedding, Sharpness: sharpness);
            return new(match.IsMatch ? RecognitionOutcome.Known : RecognitionOutcome.Unknown, match,
                Embedding: probeEmbedding, Sharpness: sharpness);
        }
        catch
        {
            // Native/database exception payloads may contain sensitive paths or inputs.
            // Report only a bounded reason code after P1 sequence/epoch admission.
            return FaceRecognitionResult.Unavailable(stage);
        }
    }

    private static bool IsValidMatch([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] FaceMatch? match) =>
        match != null && double.IsFinite(match.Similarity) && double.IsFinite(match.SecondBestSimilarity) &&
        (!match.IsMatch || (match.PersonId is > 0 && !string.IsNullOrWhiteSpace(match.PersonName))) &&
        (match.IsMatch || !match.PersonId.HasValue);

    /// <summary>
    /// REC-1 R4: matches a track's fused embedding with the gallery's own rules.
    /// Null (never an exception) when there is no valid answer: the stabilizer
    /// then keeps the frame's single-frame decision.
    /// </summary>
    private FaceMatch? MatchFusedEmbedding(float[] embedding)
    {
        try
        {
            if (_galleryLoadFailed || !_gallery.Health.CanMatch) return null;
            var match = _gallery.Match(embedding);
            return IsValidMatch(match) ? match : null;
        }
        catch
        {
            return null;
        }
    }

    private void ReportRecognitionHealth(
        CameraFrameTask task, RecognitionFailure failure, bool validRecognition)
    {
        var status = _recognitionHealth.GetOrAdd(task.Order.CameraKey, _ => new());
        lock (status.Sync)
        {
            // Health writes can also finish out of order after state admission.
            if (task.Order.Generation < status.Epoch ||
                (task.Order.Generation == status.Epoch && task.Order.Sequence <= status.Sequence))
                return;
            status.Epoch = task.Order.Generation;
            status.Sequence = task.Order.Sequence;
            // Empty/quality-rejected frames refresh the last observed health,
            // but cannot assert recovery without successful recognition evidence.
            if (failure == RecognitionFailure.None && !validRecognition)
            {
                failure = status.Failure;
            }
            bool healthy = failure == RecognitionFailure.None;
            bool changed = status.Healthy != healthy;
            bool recovered = status.Healthy == false && healthy;
            status.Healthy = healthy;
            status.Failure = failure;
            status.Details = healthy ? (_gallery.Health.HasCoverageGap
                    ? "Degraded: gallery coverage incomplete; identity-unverified observations require review"
                    : validRecognition ? "Ready: fresh inference succeeded" : status.Details)
                : failure == RecognitionFailure.ModelUnavailable
                        ? "Restart required: repair model installation and restart worker"
                        : "Unavailable: " + failure + "; fresh valid evidence required for recovery";
            DateTime now = _recognitionClock.GetUtcNow().UtcDateTime;
            PersistRecognitionHealth(task.Order.CameraKey, status, now);

            // One notification per transition, with separate one-minute bounds
            // for degradation and recovery even if a dependency flaps rapidly.
            if (!healthy && changed && (now - status.LastDegradedNoticeUtc).TotalMinutes >= 1)
            {
                status.LastDegradedNoticeUtc = now;
                _logger.LogWarning("Face recognition degraded ({Reason}); face events suppressed.", failure);
                SaveRecognitionHealthNotice("Face recognition unavailable; face events suppressed. Reason: " + failure, "Warning");
            }
            else if (recovered && (now - status.LastRecoveredNoticeUtc).TotalMinutes >= 1)
            {
                status.LastRecoveredNoticeUtc = now;
                _logger.LogInformation("Face recognition recovered; fresh evidence is required for confirmation.");
                SaveRecognitionHealthNotice("Face recognition recovered; confirmation restarted from fresh evidence.", "Info");
            }
        }
    }

    private void InitializeRecognitionHealth(string key, long epoch)
    {
        var status = _recognitionHealth.GetOrAdd(key, _ => new());
        lock (status.Sync)
        {
            status.Epoch = epoch;
            status.Sequence = 0;
            status.Healthy = !_galleryLoadFailed && _gallery.Health.CanMatch && _embedder.IsAvailable;
            status.Failure = status.Healthy == true ? RecognitionFailure.None : RecognitionFailure.GalleryUnavailable;
            status.Details = status.Healthy == true ? "Ready: awaiting fresh recognition evidence"
                : "Unavailable: gallery or model not ready; see gallery health";
            PersistRecognitionHealth(key, status, _recognitionClock.GetUtcNow().UtcDateTime);
        }
    }

    private void UpdateGalleryHealth()
    {
        var health = _gallery.Health;
        var status = _recognitionHealth.GetOrAdd("gallery", _ => new());
        lock (status.Sync)
        {
            bool? wasHealthy = status.Healthy;
            bool wasDegraded = status.Details.StartsWith("Degraded:", StringComparison.Ordinal);
            status.Healthy = !_recognitionActive || (!_galleryLoadFailed && health.CanMatch && _embedder.IsAvailable);
            status.Details = !_recognitionActive ? "Disabled: face recognition disabled in configuration"
                : health.RestartRequired || !_embedder.IsAvailable ? "Restart required: repair model installation and restart worker"
                : status.Healthy != true ? $"Unavailable: {health.Failure}; automatic retry with 5-60 second backoff"
                : health.State == GalleryLoadState.Degraded
                    ? $"Degraded: {health.RejectedInputs} rejected input(s); {health.UncoveredPersonIds?.Count ?? 0} identity coverage gap(s). " +
                      (health.HasCoverageGap ? "All identities unverified; review observations only; no face-based access grants. PersonIds: " + string.Join(",", health.UncoveredPersonIds!.Take(20))
                          : "Matching coverage retained; repair rejected photos.")
                    : health.State == GalleryLoadState.Empty ? "Empty: enrollment loaded successfully; no enrolled templates"
                    : "Ready: gallery loaded; fresh evidence required for recognition";
            DateTime now = _recognitionClock.GetUtcNow().UtcDateTime;
            bool degraded = status.Healthy != true || health.State == GalleryLoadState.Degraded;
            bool changed = wasHealthy != status.Healthy || wasDegraded != (health.State == GalleryLoadState.Degraded);
            if (changed && degraded && (now - status.LastDegradedNoticeUtc).TotalMinutes >= 1)
            {
                status.LastDegradedNoticeUtc = now;
                _logger.LogWarning("Recognition gallery health changed: {State}; {Reason}.", health.State, health.Failure);
                SaveRecognitionHealthNotice(status.Details, "Warning");
            }
            else if (changed && !degraded && (wasHealthy == false || wasDegraded) &&
                     (now - status.LastRecoveredNoticeUtc).TotalMinutes >= 1)
            {
                status.LastRecoveredNoticeUtc = now;
                _logger.LogInformation("Recognition gallery recovered; fresh recognition evidence required.");
                SaveRecognitionHealthNotice("Recognition gallery recovered; fresh recognition evidence required.", "Info");
            }
            PersistRecognitionHealth("gallery", status, now);
        }
    }

    private void PersistRecognitionHealth(string key, RecognitionHealthState status, DateTime now)
    {
        // State changes never bypass the per-row write budget. Failed writes
        // consume the budget too. In-memory status is always updated first.
        if ((now - status.LastWriteUtc).TotalSeconds < RecognitionHealthWriteSeconds) return;
        status.LastWriteUtc = now;
        try
        {
            _database.SaveDeviceHealth(new DeviceHealth
            {
                DeviceId = "__recognition:" + key + "__", DeviceType = "Service",
                IsOnline = status.Healthy == true, LastSeenUtc = now, Details = status.Details
            });
        }
        catch { _logger.LogDebug("Could not persist recognition health."); }
    }

    private void FlushRecognitionHealth()
    {
        UpdateGalleryHealth();
        foreach (var (key, status) in _recognitionHealth)
        {
            if (key == "gallery") continue;
            lock (status.Sync)
            {
                if (_cameraPipelines.TryGetValue(key, out var session) && session.Generation == status.Epoch)
                    PersistRecognitionHealth(key, status, _recognitionClock.GetUtcNow().UtcDateTime);
            }
        }
    }

    private async Task RunRecognitionHealthAsync(CancellationToken token)
    {
        FlushRecognitionHealth();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), _recognitionClock);
        try { while (await timer.WaitForNextTickAsync(token)) FlushRecognitionHealth(); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void SaveRecognitionHealthNotice(string message, string level)
    {
        try
        {
            _database.SaveAlert(new Alert
            {
                TimestampUtc = DateTime.UtcNow, AlertSource = "Recognition health",
                Message = message, AlertLevel = level, IsAcknowledged = false
            });
        }
        catch { _logger.LogDebug("Could not persist recognition health notification."); }
    }

    /// <summary>
    /// PERF-1: one Information line per camera when its detector input size is
    /// first seen or changes (frame size, input size, cap) - the live proof
    /// that a per-camera cap is in force.
    /// </summary>
    private void LogDetectionInputOnce(string cameraName, Mat frame, Size inputSize, int maxSide)
    {
        var current = (inputSize.Width, inputSize.Height, maxSide);
        if (_loggedDetectionInput.TryGetValue(cameraName, out var previous) && previous == current)
            return;

        _loggedDetectionInput[cameraName] = current;
        _logger.LogInformation(
            "[{Camera}] Face detection runs at {InputWidth}x{InputHeight} for {FrameWidth}x{FrameHeight} frames (cap {MaxSide}; 0 = full resolution).",
            cameraName, inputSize.Width, inputSize.Height, frame.Width, frame.Height, maxSide);
    }

    /// <summary>Laplacian variance of the aligned 112x112 crop - the
    /// standard cheap sharpness measure (higher = sharper).</summary>
    private static double AlignedSharpness(byte[] alignedBytes)
    {
        using var gray = Cv2.ImDecode(alignedBytes, ImreadModes.Grayscale);

        if (gray.Empty())
            return double.MaxValue; // undecodable -> let the embedder decide

        using var laplacian = new Mat();
        Cv2.Laplacian(gray, laplacian, MatType.CV_64F);
        Cv2.MeanStdDev(laplacian, out _, out var sigma);

        return sigma.Val0 * sigma.Val0;
    }

    private void SaveHealth(
        string cameraName,
        bool online,
        double? fps = null,
        int? reconnectCount = null,
        int? emptyReads = null,
        string? resolution = null,
        string? details = null,
        DateTime? lastFrameUtc = null)
    {
        try
        {
            _database.SaveDeviceHealth(new DeviceHealth
            {
                DeviceId = cameraName,
                DeviceType = "Camera",
                IsOnline = online,
                Fps = fps,
                Resolution = resolution,
                ReconnectCount = reconnectCount,
                EmptyReads = emptyReads,
                Details = details,
                LastSeenUtc = DateTime.UtcNow,
                // OPS-2c: null keeps the stored value (the databases COALESCE it).
                LastFrameUtc = lastFrameUtc
            });
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not save device health.");
        }
    }

    // OPS-2c: the persisted last frame time seeds the outage clock.
    private DateTime? ReadPersistedLastFrameUtc(string cameraName)
    {
        try
        {
            return _database.GetDeviceHealths()
                .FirstOrDefault(h => string.Equals(h.DeviceId, cameraName, StringComparison.Ordinal) &&
                                     string.Equals(h.DeviceType, "Camera", StringComparison.OrdinalIgnoreCase))
                ?.LastFrameUtc;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read the last frame time of {Camera}.", cameraName);
            return null;
        }
    }

    // OPS-2c: called on all three offline paths (capture stalled, connection failed,
    // frame stream stopped). One alert per outage (HealthAlertPublisher dedupes
    // across restarts by the episode key).
    private void ObserveCameraOutage(CameraConfig cam, CameraOutageClock outage)
    {
        DateTime now = DateTime.UtcNow;
        HealthEpisode episode = outage.ObserveOffline(now);
        if (!outage.IsAlertDue(now, _alerts.CameraOfflineThresholdMinutes()))
            return;

        outage.MarkAlerted();
        string message =
            $"Camera '{CampusGuard.Core.Application.Activity.ActivityDevices.DisplayName(cam.Name)}' offline: no frame since {HealthAlertPublisher.Local(episode.StartUtc)} " +
            $"({HealthAlertPublisher.Minutes(now - episode.StartUtc)})" +
            (outage.LastFrameUtc is null ? ", when this Worker began watching it" : "") +
            ". Check power, network and RTSP credentials.";
        _healthAlerts.RaiseOpened(episode, cam.Name, message, $"Camera offline: {cam.Name}");
    }

    // OPS-2c: "restored" only for an outage that was raised: here, or by an earlier
    // Worker process (possible only when the outage outlasted the threshold).
    private void CameraOutageEnded(CameraConfig cam, CameraOutageEnd end)
    {
        _logger.LogInformation(
            "[{Camera}] Frames again after {Seconds:0}s without a frame.", cam.Name, end.Duration.TotalSeconds);

        if (!end.AlertedHere &&
            end.Duration < TimeSpan.FromMinutes(_alerts.CameraOfflineThresholdMinutes()))
            return;

        _healthAlerts.RaiseRestored(
            end.Episode,
            cam.Name,
            $"Camera '{CampusGuard.Core.Application.Activity.ActivityDevices.DisplayName(cam.Name)}' restored: frames again after {HealthAlertPublisher.Minutes(end.Duration)} without a frame.",
            $"Camera restored: {cam.Name}");
    }

    private string? SaveAnprRoiOverlay(
        Mat frame,
        Rect roi,
        string cameraName,
        string matchKey,
        DateTime utc)
    {
        try
        {
            if (frame.Empty())
                return null;

            Rect box = AnprShadowCropDiagnostics.Clamp(
                roi,
                frame.Width,
                frame.Height);
            if (box.Width <= 0 || box.Height <= 0)
                return null;

            Directory.CreateDirectory(_anprRoiOverlayDir);
            using var overlay = frame.Clone();
            Scalar accent = new(0, 255, 0);
            Cv2.Rectangle(overlay, box, accent, 3, LineTypes.AntiAlias);

            string label = $"ANPR ROI: {matchKey}";
            int baseline;
            Size textSize = Cv2.GetTextSize(
                label,
                HersheyFonts.HersheySimplex,
                0.8,
                2,
                out baseline);
            int labelX = Math.Clamp(box.X, 0, Math.Max(0, frame.Width - textSize.Width - 8));
            int labelY = Math.Max(textSize.Height + 8, box.Y - 8);
            var labelRect = new Rect(
                labelX,
                Math.Max(0, labelY - textSize.Height - 7),
                Math.Min(frame.Width - labelX, textSize.Width + 8),
                Math.Min(frame.Height, textSize.Height + baseline + 10));
            Cv2.Rectangle(overlay, labelRect, Scalar.Black, -1);
            Cv2.PutText(
                overlay,
                label,
                new Point(labelX + 4, labelY),
                HersheyFonts.HersheySimplex,
                0.8,
                accent,
                2,
                LineTypes.AntiAlias);

            string safeCamera = Sanitize(cameraName);
            if (safeCamera.Length > 80)
                safeCamera = safeCamera[..80];
            string safeKey = Sanitize(matchKey);
            if (safeKey.Length > 30)
                safeKey = safeKey[..30];

            string path = Path.Combine(
                _anprRoiOverlayDir,
                $"roi_{safeCamera}_{utc:yyyyMMdd_HHmmss_fff}_{safeKey}.jpg");

            return Cv2.ImWrite(path, overlay) ? path : null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to save ANPR ROI overlay.");
            return null;
        }
    }

    private string? SaveRejectedCandidateOverlay(
        Mat frame,
        PlateCandidateDiagnostic candidate,
        string cameraName,
        DateTime utc)
    {
        try
        {
            if (frame.Empty())
                return null;

            Directory.CreateDirectory(_anprRejectedCandidateDir);
            using var overlay = frame.Clone();
            Rect box = AnprShadowCropDiagnostics.Clamp(
                candidate.Box, frame.Width, frame.Height);

            if (box.Width <= 0 || box.Height <= 0)
                return null;

            Cv2.Rectangle(overlay, box, Scalar.Red, 3, LineTypes.AntiAlias);

            string label = $"REJECTED {candidate.Integrity.Reason}";
            int baseline;
            Size textSize = Cv2.GetTextSize(
                label,
                HersheyFonts.HersheySimplex,
                0.8,
                2,
                out baseline);
            int labelX = Math.Clamp(box.X, 0, Math.Max(0, frame.Width - textSize.Width - 8));
            int labelY = Math.Max(textSize.Height + 8, box.Y - 8);
            var labelRect = new Rect(
                labelX,
                Math.Max(0, labelY - textSize.Height - 7),
                Math.Min(frame.Width - labelX, textSize.Width + 8),
                Math.Min(frame.Height, textSize.Height + baseline + 10));
            Cv2.Rectangle(overlay, labelRect, Scalar.Black, -1);
            Cv2.PutText(
                overlay,
                label,
                new Point(labelX + 4, labelY),
                HersheyFonts.HersheySimplex,
                0.8,
                Scalar.Red,
                2,
                LineTypes.AntiAlias);

            string safeCamera = Sanitize(cameraName);
            if (safeCamera.Length > 80)
                safeCamera = safeCamera[..80];
            string reason = Sanitize(candidate.Integrity.Reason.ToString());

            string path = Path.Combine(
                _anprRejectedCandidateDir,
                $"rejected_{safeCamera}_{utc:yyyyMMdd_HHmmss_fff}_{reason}.jpg");

            return Cv2.ImWrite(path, overlay) ? path : null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to save rejected ANPR candidate overlay.");
            return null;
        }
    }

    private string? SaveShadowDiagnosticCrop(
        Mat frame,
        PlateResult plate,
        string cameraName,
        DateTime utc,
        string primaryText,
        string shadowText)
    {
        try
        {
            Rect box = AnprShadowCropDiagnostics.Clamp(
                plate.Box, frame.Width, frame.Height);
            if (box.Width <= 0 || box.Height <= 0)
                return null;

            int marginX = Math.Max(2, box.Width / 10);
            int marginY = Math.Max(2, box.Height / 10);
            int x = Math.Max(0, box.X - marginX);
            int y = Math.Max(0, box.Y - marginY);
            int right = Math.Min(frame.Width, box.Right + marginX);
            int bottom = Math.Min(frame.Height, box.Bottom + marginY);
            var expanded = new Rect(x, y, right - x, bottom - y);

            if (expanded.Width <= 0 || expanded.Height <= 0)
                return null;

            Directory.CreateDirectory(_anprShadowCropDir);
            string primary = string.IsNullOrWhiteSpace(primaryText)
                ? "blank"
                : primaryText;
            string shadow = string.IsNullOrWhiteSpace(shadowText)
                ? "blank"
                : shadowText;
            string safeCamera = Sanitize(cameraName);
            if (safeCamera.Length > 80)
                safeCamera = safeCamera[..80];

            string safePrimary = Sanitize(primary);
            if (safePrimary.Length > 16)
                safePrimary = safePrimary[..16];

            string safeShadow = Sanitize(shadow);
            if (safeShadow.Length > 16)
                safeShadow = safeShadow[..16];

            string path = Path.Combine(
                _anprShadowCropDir,
                $"crop_{safeCamera}_{utc:yyyyMMdd_HHmmss_fff}_crnn-{safePrimary}_paddle-{safeShadow}.jpg");

            using var crop = new Mat(frame, expanded);
            return Cv2.ImWrite(path, crop) ? path : null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to save ANPR shadow diagnostic crop.");
            return null;
        }
    }

    /// <summary>
    /// Capture-time digital crop-zoom (OpenCvCameraAdapter.PreEncodeTransform).
    /// Returns a new Mat the adapter encodes and disposes, or null to keep the
    /// full frame; the geometry lives in RoiCropZoom (same rules as the old
    /// ApplyRoi: fractions of the frame, crops under 16 px rejected, cubic
    /// upscale). A failure is logged and can never blank the camera.
    /// </summary>
    private Mat? CropZoomForCapture(string cameraName, Mat frame, RoiRegion roi)
    {
        try
        {
            return RoiCropZoom.Apply(frame, roi);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[{Camera}] ROI crop-zoom failed - using the full frame.", cameraName);
            return null;
        }
    }

    // Publish only a completed image. Staging files have no supported evidence
    // prefix, and the final move never overwrites an earlier observation.
    // No recognition lock is needed: each crop and staging file has its own ID.
    private bool TryWriteFaceSnapshot(Mat image, string name)
    {
        string? staged = null;
        bool ownsStaged = false;
        try
        {
            Directory.CreateDirectory(_snapshotDir);
            staged = Path.Combine(_snapshotDir, $".face-{Guid.NewGuid():N}.jpg");
            using (var reservation = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                ownsStaged = true;

            if (!_writeFaceImage(staged, image))
            {
                _logger.LogWarning("Face evidence unavailable: image writer reported failure.");
                return false;
            }

            var written = new FileInfo(staged);
            if (!written.Exists || written.Length == 0)
            {
                _logger.LogWarning("Face evidence unavailable: image writer produced no file content.");
                return false;
            }

            File.Move(staged, Path.Combine(_snapshotDir, name), overwrite: false);
            ownsStaged = false;
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Face evidence unavailable: snapshot could not be published.");
            return false;
        }
        finally
        {
            if (ownsStaged && staged != null)
            {
                try { File.Delete(staged); }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not remove an unpublished face snapshot staging file.");
                }
            }
        }
    }

    private string? SaveMatchSnapshot(
        Mat frame,
        FaceRect faceBox,
        DateTime utc,
        string cameraName,
        string identity, bool identityVerified = true)
    {
        try
        {
            int marginX = faceBox.Width / 4;
            int marginY = faceBox.Height / 4;

            int x = Math.Max(faceBox.X - marginX, 0);
            int y = Math.Max(faceBox.Y - marginY, 0);
            int right = Math.Min(faceBox.X + faceBox.Width + marginX, frame.Width);
            int bottom = Math.Min(faceBox.Y + faceBox.Height + marginY, frame.Height);

            if (right - x <= 0 || bottom - y <= 0)
                return null;

            Directory.CreateDirectory(_snapshotDir);

            // The NAME (not the full path) is what gets recorded on the
            // AccessLog and served via /snapshots/{name} (P1b exact
            // evidence path - no nearest-file guessing).
            string name =
                $"{(identityVerified ? "match" : "review")}_{Sanitize(cameraName)}_{utc:yyyyMMdd_HHmmss_fff}_{Sanitize(identity)}_{Guid.NewGuid():N}.jpg";
            string file = Path.Combine(_snapshotDir, name);

            using var crop = new Mat(frame, new Rect(x, y, right - x, bottom - y)).Clone();
            if (!TryWriteFaceSnapshot(crop, name)) return null;

            _logger.LogInformation("Face evidence snapshot saved: {File}", file);
            return name;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to save known-face match snapshot.");
            return null;
        }
    }

    private string? SaveSnapshot(Mat frame, FaceRect faceBox, DateTime utc, string cameraName)
    {
        try
        {
            // Widen the crop by 25% on each side for context, clamped to
            // the frame bounds.
            int marginX = faceBox.Width / 4;
            int marginY = faceBox.Height / 4;

            int x = Math.Max(faceBox.X - marginX, 0);
            int y = Math.Max(faceBox.Y - marginY, 0);
            int right = Math.Min(faceBox.X + faceBox.Width + marginX, frame.Width);
            int bottom = Math.Min(faceBox.Y + faceBox.Height + marginY, frame.Height);

            if (right - x <= 0 || bottom - y <= 0)
                return null;

            Directory.CreateDirectory(_snapshotDir);

            string name = $"unknown_{Sanitize(cameraName)}_{utc:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}.jpg";
            string file = Path.Combine(_snapshotDir, name);

            using var crop = new Mat(frame, new Rect(x, y, right - x, bottom - y)).Clone();
            if (!TryWriteFaceSnapshot(crop, name)) return null;

            if (_recognition.SaveUnknownFullFrames)
            {
                string? fullFrameName = UnknownEvidenceFiles.GetFullFrameFileName(name);
                if (!string.IsNullOrWhiteSpace(fullFrameName))
                {
                    // The optional context image shares the crop's unique token.
                    // Its failure cannot invalidate a successfully published crop.
                    if (TryWriteFaceSnapshot(frame, fullFrameName))
                        _logger.LogInformation("Unknown full camera frame saved: {File}",
                            Path.Combine(_snapshotDir, fullFrameName));
                    else
                        _logger.LogWarning("Unknown face crop saved; paired full-frame evidence is unavailable.");
                }
            }

            _logger.LogInformation("Unknown face snapshot saved: {File}", file);
            return name;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to save unknown-face snapshot.");
            return null;
        }
    }

    private static void DrawOverlays(Mat mat, StabilizedFace[] faces)
    {
        foreach (var face in faces)
        {
            var color = face.State switch
            {
                FaceState.LowQuality => Scalar.Yellow,
                FaceState.Unknown => Scalar.Red,
                FaceState.DetectionOnly => Scalar.Lime,
                _ => face.Category switch
                {
                    PersonCategory.Blacklist => Scalar.Red,
                    PersonCategory.Vip => new Scalar(0, 215, 255),
                    _ => Scalar.Lime
                }
            };

            var box = new Rect(face.Face.Box.X, face.Face.Box.Y,
                face.Face.Box.Width, face.Face.Box.Height);

            Cv2.Rectangle(mat, box, color, 2);

            Cv2.PutText(
                mat,
                face.Label,
                new Point(box.X, Math.Max(box.Y - 10, 12)),
                HersheyFonts.HersheySimplex,
                0.6,
                color,
                2);
        }
    }

    private static void TryDestroyWindow(string window)
    {
        try
        {
            Cv2.DestroyWindow(window);
        }
        catch
        {
            // The window may not exist - nothing to clean up.
        }
    }

    /// <summary>
    /// Hides URL userinfo and query-string credentials for log output -
    /// camera credentials never sit in plain text in the log files of a
    /// security product (SEC-1: one rule, CameraSourceUrl.Redact).
    /// </summary>
    private static string MaskSource(string source) =>
        CameraSourceUrl.Redact(source);

    /// <summary>
    /// SEC-1: composes the protected userinfo into the clean source at connect
    /// time only. Fails closed: an unreadable credential throws before any
    /// connection attempt and health shows "Credential unreadable". A legacy row
    /// that still carries plain-text userinfo connects as before, with one
    /// warning, until the startup migration protects it.
    /// </summary>
    private string ResolveConnectSource(CameraConfig cam)
    {
        if (CameraConnectSource.IsLegacyPlainText(cam) && _legacyCredentialWarned.TryAdd(cam.Name, 0))
        {
            _logger.LogWarning(
                "[{Camera}] Credentials are still stored in plain text in the camera source. " +
                "Restart the dashboard or the worker to move them to protected storage.",
                cam.Name);
        }

        return CameraConnectSource.Resolve(cam, _services.GetService<ICameraCredentialProtector>());
    }

    /// <summary>SEC-1: an appsettings seed with userinfo is stored clean plus protected.</summary>
    private void SeparateSeedCredential(CameraConfig cam)
    {
        var (clean, userInfo) = CameraSourceUrl.Split(cam.Source);
        if (userInfo is null)
            return;

        var protector = _services.GetService<ICameraCredentialProtector>()
            ?? throw new CameraCredentialUnavailableException();
        cam.SourceCredential = protector.Protect(userInfo);
        cam.Source = clean;
    }

    private static string Sanitize(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();

        var chars = value
            .Select(c => invalid.Contains(c) || c == ' ' ? '-' : c)
            .ToArray();

        string result = new string(chars).Trim('-');

        return result.Length == 0 ? "camera" : result;
    }
}
