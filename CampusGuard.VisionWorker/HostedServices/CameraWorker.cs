using System.Collections.Concurrent;
using System.Threading.Channels;
using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Application.AccessLogs.Queries;
using CampusGuard.Core.Application.Vehicles.Queries;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Hardware;
using CampusGuard.VisionWorker.Clips;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Pipeline;
using CampusGuard.Core.Application.Common;
using CampusGuard.Infrastructure.AI.Anpr;
using CampusGuard.VisionWorker.Plates;
using CampusGuard.VisionWorker.Notifications;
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
    string OperationalPurpose = "Observation", bool IsEntryExitSource = false);

/// <summary>
/// Vision ingestion pipeline. Producers (one per configured camera)
/// capture frames into a bounded channel with DropOldest backpressure;
/// consumers (one per camera, each with its OWN detector - FaceDetectorYN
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
public class CameraWorker : BackgroundService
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
    private readonly ILivenessDetector _liveness;
    private readonly bool _livenessEnforce;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _anprFrameSeq = new();
    private readonly PlateWatchlistService _plateWatchlist;

    private readonly Channel<CameraFrameTask> _channel;
    private readonly ConcurrentDictionary<string, int> _personIds = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTime> _plateCooldowns = new(StringComparer.Ordinal);
    private readonly string _snapshotDir;
    private readonly string _plateCropDir;

    private bool _recognitionActive;
    private string? _previewCamera;
    private bool _windowShown;
    private DateTime _nextWindowCheckUtc = DateTime.MinValue;
    private FileSystemWatcher? _enrollWatcher;
    private readonly SemaphoreSlim _reloadGate = new(1, 1);
    private int _reloadPending;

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
        IOptions<CameraSettings> options,
        IOptions<MultiCameraSettings> multiOptions,
        IOptions<RecognitionSettings> recognitionOptions,
        LiveEventBroadcaster broadcaster,
        AlertNotificationService alerts,
        ILivenessDetector liveness)
    {
        _logger = logger;
        _services = services;
        _mediator = mediator;
        _database = database;
        _embedder = embedder;
        _gallery = gallery;
        _stabilizer = stabilizer;
        _clips = clips;
        _plateWatchlist = plateWatchlist;
        _settings = options.Value;
        _multi = multiOptions.Value;
        _recognition = recognitionOptions.Value;
        _broadcaster = broadcaster;
        _alerts = alerts;
        _liveness = liveness;
        _livenessEnforce = string.Equals(
            _recognition.LivenessMode, "Enforce", StringComparison.OrdinalIgnoreCase);

        // Small buffer on purpose: the consumer runs slightly slower than
        // capture, so a big buffer just accumulates LATENCY - the preview
        // ends up showing seconds-old frames and looks frozen. 8 frames
        // (<1s) with DropOldest keeps the pipeline on FRESH frames.
        _channel = Channel.CreateBounded<CameraFrameTask>(new BoundedChannelOptions(8)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleWriter = false,
            SingleReader = false
        });

        string dbPath = _recognition.DatabasePath;
        if (!Path.IsPathRooted(dbPath))
            dbPath = Path.Combine(AppContext.BaseDirectory, dbPath);

        _snapshotDir = Path.Combine(
            Path.GetDirectoryName(dbPath) ?? AppContext.BaseDirectory, "unknown");
        _plateCropDir = Path.Combine(
            Path.GetDirectoryName(dbPath) ?? AppContext.BaseDirectory, "plates");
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

        var cameras = ResolveCameras();
        var enabled = cameras.Where(c => c.Enabled).ToList();

        foreach (var cam in cameras)
        {
            _logger.LogInformation(
                "Camera: {Name} | Source: {Source} | Enabled: {Enabled} | Preview: {Preview} | Direction: {Direction} | Purpose: {Purpose} | Role: {OperationalPurpose} | EntryExitSource: {IsEntryExitSource}",
                cam.Name, MaskSource(cam.Source), cam.Enabled, cam.ShowPreview, cam.Direction, cam.Purpose, cam.OperationalPurpose, cam.IsEntryExitSource);
        }

        if (enabled.Count == 0)
        {
            _logger.LogWarning("No enabled cameras in configuration.");
            return;
        }

        _recognitionActive = _recognition.Enabled;

        if (_recognitionActive)
        {
            await _broadcaster.StartAsync(stoppingToken);
            _logger.LogInformation("Loading face gallery...");
            _gallery.Load();
            RefreshPersonIds();
            StartEnrollWatcher();

            _plateWatchlist.Load();
            _plateWatchlist.StartWatcher();
        }

        if (enabled.Count == 1 && enabled[0].ShowPreview)
        {
            _previewCamera = enabled[0].Name;
        }
        else if (enabled.Any(c => c.ShowPreview))
        {
            _logger.LogWarning(
                "Preview windows are available in single-camera mode only " +
                "(multi-camera preview arrives in M2); the dashboard is the " +
                "multi-camera viewer.");
        }

        // One consumer per camera: each owns its detector, and with a
        // single-camera preview the window keeps its thread affinity.
        int consumerCount = Math.Clamp(enabled.Count, 1, 4);

        bool needsAnpr = enabled.Any(c => c.Purpose is "Plate" or "Both");

        var consumers = Enumerable.Range(1, consumerCount)
            .Select(_ => Task.Run(() => ConsumeAsync(stoppingToken, needsAnpr), CancellationToken.None))
            .ToArray();

        var producers = enabled
            .Select(cam => Task.Run(() => ProduceAsync(cam, stoppingToken), CancellationToken.None))
            .ToArray();

        try
        {
            await Task.WhenAll(producers);
        }
        catch (OperationCanceledException)
        {
            // Normal on shutdown.
        }

        _channel.Writer.TryComplete();

        try
        {
            await Task.WhenAll(consumers);
        }
        catch (OperationCanceledException)
        {
            // Normal on shutdown.
        }

        _enrollWatcher?.Dispose();
        _plateWatchlist.StopWatcher();

        if (_previewCamera != null)
            TryDestroyWindow("Face Recognition - " + _previewCamera);

        _logger.LogInformation("All camera pipelines stopped. Worker stopped.");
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

    private void QueueGalleryReload()
    {
        // Coalesce bursts (a 5-photo enrollment fires dozens of events)
        // into one reload; an event arriving DURING a reload queues one
        // trailing reload, so the final folder state always wins.
        if (Interlocked.Exchange(ref _reloadPending, 1) == 1)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(2000);
                await _reloadGate.WaitAsync();

                try
                {
                    Interlocked.Exchange(ref _reloadPending, 0);
                    _logger.LogInformation("Enroll folder changed - reloading gallery...");
                    _gallery.Load();
                    RefreshPersonIds();
                }
                finally
                {
                    _reloadGate.Release();
                }
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref _reloadPending, 0);
                _logger.LogWarning(ex, "Gallery reload failed; previous gallery stays active.");
            }
        });
    }

    private List<CameraConfig> ResolveCameras()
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
            _logger.LogWarning(ex,
                "Could not read cameras from the database - falling back to appsettings.");
            stored = new List<CameraDevice>();
        }

        if (stored.Count > 0)
        {
            _logger.LogInformation(
                "Cameras loaded from database: {Count} (manage them on the dashboard's Cameras page).",
                stored.Count);

            return stored.Select(ToConfig).ToList();
        }

        var seed = new List<CameraConfig>();

        if (_multi.Cameras.Count > 0)
        {
            _logger.LogInformation(
                "Multi-camera mode: {Count} camera(s) configured (seeding the database from appsettings).",
                _multi.Cameras.Count);

            seed.AddRange(_multi.Cameras);
        }
        else
        {
            _logger.LogInformation(
                "Single-camera mode (legacy CameraSettings section; seeding the database).");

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
                _database.SaveCamera(new CameraDevice
                {
                    Name = cam.Name,
                    Source = cam.Source,
                    Enabled = cam.Enabled,
                    ShowPreview = cam.ShowPreview,
                    Direction = cam.Direction,
                    Purpose = cam.Purpose
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Could not seed camera {Name} into the database.", cam.Name);
            }
        }

        return seed;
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
        CameraFrameTask task, CoreFaceDetection detection)
    {
        if (!_recognition.LivenessEnabled || !_liveness.IsAvailable)
            return (false, null);

        if (Math.Min(detection.Box.Width, detection.Box.Height) < _recognition.LivenessMinFacePx)
            return (false, null);

        try
        {
            var result = await _liveness.VerifyLivenessAsync(task.FrameBytes, detection);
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
        Name = device.Name,
        Source = device.Source,
        Enabled = device.Enabled,
        ShowPreview = device.ShowPreview,
        Direction = device.Direction,
        Purpose = device.Purpose,
        OperationalPurpose = device.OperationalPurpose,
        IsEntryExitSource = device.IsEntryExitSource,
        AssociatedAccessPointId = device.AssociatedAccessPointId
    };

    private async Task ProduceAsync(CameraConfig cam, CancellationToken stoppingToken)
    {
        var adapter = new OpenCvCameraAdapter(cam.Name, cam.Name);

        _logger.LogInformation(
            "[{Camera}] Pipeline started. Source: {Source}", cam.Name, MaskSource(cam.Source));

        int consecutiveFailures = 0;
        DateTime? downSinceUtc = null;
        bool offlineNotified = false;
        DateTime lastHeartbeatUtc = DateTime.MinValue;
        int framesSinceHeartbeat = 0;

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
                        await adapter.ConnectAsync(cam.Source);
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

                        SaveHealth(cam.Name, online: true);

                        if (offlineNotified)
                            _logger.LogInformation("[{Camera}] Back online after outage.", cam.Name);
                        downSinceUtc = null;
                        offlineNotified = false;
                    }
                    catch (Exception ex)
                    {
                        consecutiveFailures++;
                        int baseDelay = _settings.ReconnectDelaySeconds > 0 ? _settings.ReconnectDelaySeconds : 5;
                        // Exponential backoff: 5, 10, 20, 40, 60 (max 60 seconds)
                        int delaySeconds = Math.Min(60, baseDelay * (int)Math.Pow(2, Math.Min(10, consecutiveFailures - 1)));

                        _logger.LogError(
                            "[{Camera}] Connection failed: {Error}. Retrying in {Delay}s...",
                            cam.Name, ex.Message, delaySeconds);

                        SaveHealth(cam.Name, online: false);

                        downSinceUtc ??= DateTime.UtcNow;
                        if (!offlineNotified &&
                            (DateTime.UtcNow - downSinceUtc.Value).TotalMinutes >=
                                _alerts.CameraOfflineThresholdMinutes())
                        {
                            offlineNotified = true;
                            string offlineMessage =
                                $"Camera '{cam.Name}' has been unreachable since " +
                                $"{downSinceUtc.Value.ToLocalTime():yyyy-MM-dd HH:mm:ss} " +
                                $"({(int)(DateTime.UtcNow - downSinceUtc.Value).TotalMinutes} minutes). " +
                                "Check power, network and RTSP credentials.";

                            SaveOperationalAlert(cam.Name, offlineMessage, "High");
                            _alerts.Notify(
                                AlertNotificationService.RuleCameraOffline,
                                $"Camera offline: {cam.Name}",
                                offlineMessage);
                        }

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
                        SaveHealth(cam.Name, online: false);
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

                var frameUtc = DateTime.UtcNow;
                lastValidFrameUtc = frameUtc;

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
                    SaveHealth(cam.Name, online: true, fps);

                    _logger.LogInformation(
                        "[{Camera}] Stream health: {Fps} fps measured, " +
                        "emptyReads(last 30s)={EmptyReads}, reconnects(total)={Reconnects}.",
                        cam.Name, fps?.ToString("0.0") ?? "n/a",
                        emptyReadsSinceHeartbeat, reconnectCount);

                    lastHeartbeatUtc = frameUtc;
                    framesSinceHeartbeat = 0;
                    emptyReadsSinceHeartbeat = 0;
                }

                await _channel.Writer.WriteAsync(
                    new CameraFrameTask(cam.Name, cam.Direction, cam.Purpose, frame, frameUtc, cam.OperationalPurpose, cam.IsEntryExitSource),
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
            _logger.LogInformation("[{Camera}] Pipeline stopped.", cam.Name);
        }
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken, bool needsAnpr)
    {
        var detector = _services.GetRequiredService<IFaceDetector>();
        var aligner = _services.GetRequiredService<IFaceAligner>();
        AnprEngine? anpr = null;

        if (needsAnpr)
        {
            anpr = _services.GetService<AnprEngine>();

            if (anpr == null)
            {
                _logger.LogWarning(
                    "A camera requests plate recognition but no ANPR engine is " +
                    "registered (UseMockAI=true?) - plate reading will be skipped.");
            }
        }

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

    private async Task ProcessFrameAsync(
        CameraFrameTask task,
        IFaceDetector detector,
        IFaceAligner aligner,
        AnprEngine? anpr,
        CancellationToken stoppingToken)
    {
        bool doFace = task.Purpose is "Face" or "Both";
        bool doPlate = task.Purpose is "Plate" or "Both";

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

        var faces = detector.Detect(task.FrameBytes);

        var quality = new bool[faces.Length];
        var matches = new FaceMatch?[faces.Length];

        for (int i = 0; i < faces.Length; i++)
        {
            quality[i] =
                Math.Min(faces[i].Box.Width, faces[i].Box.Height) >= _recognition.MinFaceSizePx &&
                faces[i].Score >= _recognition.MinDetectionScore;

            // Recognize only decent crops: tiny or blurred detections
            // produce garbage embeddings and false Unknowns.
            if (_recognitionActive && quality[i])
                matches[i] = TryMatch(task.FrameBytes, faces[i], aligner);
        }

        var frame = _stabilizer.Apply(
            task.CameraName, task.TimestampUtc, faces, matches, quality, _recognitionActive);

        Mat? mat = null;

        try
        {
            foreach (var face in frame.Faces)
            {
                if (face.FireKnownEvent)
                {
                    mat ??= Cv2.ImDecode(task.FrameBytes, ImreadModes.Color);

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

                    int? matchedPersonId = ResolvePersonId(face.Identity);
                    var matchedPerson = matchedPersonId.HasValue
                        ? _database.GetPersonById(matchedPersonId.Value)
                        : null;

                    var knownClass = ClassifyFaceEvent(task, isKnownMatch: true);
                    var liveness = await RunLivenessAsync(task, face.Face);

                    var savedLog = await _mediator.Send(new RecordAccessEventCommand(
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

                    _ = _broadcaster.BroadcastEventAsync(new AccessLogDto(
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

                    mat ??= Cv2.ImDecode(task.FrameBytes, ImreadModes.Color);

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
                    var liveness = await RunLivenessAsync(task, face.Face);

                    var savedLog = await _mediator.Send(new RecordAccessEventCommand(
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
                        SnapshotFile: snapshotFile), stoppingToken);

                    _ = _broadcaster.BroadcastEventAsync(new AccessLogDto(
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
                    mat ??= Cv2.ImDecode(task.FrameBytes, ImreadModes.Color);

                    if (mat != null && !mat.Empty())
                    {
                        DrawOverlays(mat, frame.Faces);
                        Cv2.ImShow(windowName, mat);
                        _windowShown = true;
                        Cv2.WaitKey(1);
                    }
                }
            }
        }
        finally
        {
            mat?.Dispose();
        }
    }

    /// <summary>
    /// ANPR branch: detect + read plates in this frame, apply a per-
    /// camera cooldown (a parked car should not fire ten events a
    /// minute), check the plate watchlist, persist a PlateEvent, and
    /// alert + clip on a Blacklist hit - mirroring the face pipeline's
    /// event shape so the eventual dashboard reuses the same patterns.
    /// A single-frame read is used for this first cut (no multi-frame
    /// confirmation yet); real gate footage will show whether that is
    /// needed once a camera is actually pointed at moving traffic.
    /// </summary>
    private async Task ProcessPlateAsync(
        CameraFrameTask task, AnprEngine anpr, CancellationToken stoppingToken)
    {
        using var mat = Cv2.ImDecode(task.FrameBytes, ImreadModes.Color);

        if (mat.Empty())
            return;

        List<PlateResult> plates;

        try
        {
            plates = anpr.Analyze(mat);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[{Camera}] ANPR analysis failed for a frame.", task.CameraName);
            return;
        }

        var best = plates
            .Where(p => p.Text.Length >= _recognition.PlateMinReadLength)
            .OrderByDescending(p => p.Score)
            .FirstOrDefault();

        if (best == null)
            return;

        var now = DateTime.UtcNow;
        bool passCooldown = true;

        _plateCooldowns.AddOrUpdate(task.CameraName, now, (_, last) =>
        {
            if ((now - last).TotalSeconds < _recognition.PlateEventCooldownSeconds)
            {
                passCooldown = false;
                return last;
            }

            return now;
        });

        if (!passCooldown)
            return;

        // Diagnostic sample collection for OCR tuning on real plates -
        // rides the event cooldown, so ~one crop per camera per 15s.
        if (_recognition.SavePlateCrops)
            SavePlateCrop(mat, best, task.CameraName, now);

        var lookup = _plateWatchlist.Lookup(best.Text);
        string category = lookup.Category;
        string decision = category == PersonCategory.Blacklist ? "Reject" : "Grant";

        string? clipFile = category == PersonCategory.Blacklist && _recognition.ClipOnPlateBlacklist
            ? _clips.Trigger(task.CameraName, "plate-blacklist")
            : null;

        var plateEvent = new PlateEvent
        {
            TimestampUtc = now,
            PlateText = best.Text,
            CameraId = task.CameraName,
            Score = best.Score,
            Category = category,
            Decision = decision,
            Direction = task.Direction,
            ClipFile = clipFile
        };

        // Persist all plate events to display routine traffic on the dashboard
        try
        {
            plateEvent.Id = _database.SavePlateEvent(plateEvent);

            _ = _broadcaster.BroadcastPlateEventAsync(new PlateEventDto(
                plateEvent.Id,
                plateEvent.TimestampUtc.ToLocalTime(),
                plateEvent.PlateText,
                plateEvent.CameraId,
                plateEvent.Score,
                plateEvent.Category,
                plateEvent.Decision,
                plateEvent.ClipFile,
                plateEvent.Direction));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not save plate event for {Plate}.", best.Text);
        }

        if (category == PersonCategory.Blacklist)
        {
            if (lookup.IsFuzzyMatch)
            {
                _logger.LogWarning(
                    "ALERT [BLACKLIST PLATE - FUZZY MATCH]: read '{Read}' ~ " +
                    "watchlist '{Matched}' (edit distance {Distance}) ({Score:F2}) " +
                    "at {Camera} - verify visually before acting",
                    best.Text, lookup.MatchedPlate, lookup.EditDistance, best.Score, task.CameraName);
            }
            else
            {
                _logger.LogWarning(
                    "ALERT [BLACKLIST PLATE]: {Plate} ({Score:F2}) at {Camera}",
                    best.Text, best.Score, task.CameraName);
            }

            string plateAlertMessage =
                $"Blacklist plate hit at camera '{task.CameraName}': read '{best.Text}'" +
                (lookup.IsFuzzyMatch
                    ? $" fuzzy-matched to watchlist '{lookup.MatchedPlate}' (edit distance {lookup.EditDistance})"
                    : "") +
                $", score {best.Score:F2}, at {DateTime.Now:yyyy-MM-dd HH:mm:ss}. " +
                "Verify the evidence clip before acting.";

            SaveOperationalAlert(task.CameraName, plateAlertMessage, "High");
            _alerts.Notify(
                AlertNotificationService.RuleBlacklistPlate,
                $"Blacklist plate: {(lookup.IsFuzzyMatch ? lookup.MatchedPlate : best.Text)} at {task.CameraName}",
                plateAlertMessage);
        }
        else if (category == PersonCategory.Vip)
        {
            if (lookup.IsFuzzyMatch)
            {
                _logger.LogInformation(
                    "ALERT [VIP PLATE - FUZZY MATCH]: read '{Read}' ~ watchlist '{Matched}' " +
                    "(edit distance {Distance}) ({Score:F2}) at {Camera}",
                    best.Text, lookup.MatchedPlate, lookup.EditDistance, best.Score, task.CameraName);
            }
            else
            {
                _logger.LogInformation(
                    "ALERT [VIP PLATE]: {Plate} ({Score:F2}) at {Camera}",
                    best.Text, best.Score, task.CameraName);
            }
        }
        else
        {
            _logger.LogInformation(
                "PLATE: {Plate} ({Score:F2}) at {Camera}",
                best.Text, best.Score, task.CameraName);
        }

        await Task.CompletedTask;
    }

    private FaceMatch? TryMatch(byte[] frameBytes, CoreFaceDetection face, IFaceAligner aligner)
    {
        try
        {
            byte[] aligned = aligner.AlignAndCrop(frameBytes, face);

            if (aligned.Length == 0)
                return null;

            float[]? embedding = _embedder.GetEmbedding(aligned);

            return embedding == null ? null : _gallery.Match(embedding);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Recognition failed for a face; continuing.");
            return null;
        }
    }

    private void SaveOperationalAlert(
        string source,
        string message,
        string level,
        int? accessLogId = null)
    {
        try
        {
            _database.SaveAlert(new Alert
            {
                TimestampUtc = DateTime.UtcNow,
                AlertSource = string.IsNullOrWhiteSpace(source) ? "Source unavailable" : source,
                Message = message,
                AlertLevel = level,
                IsAcknowledged = false,
                AccessLogId = accessLogId
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not persist operational alert from {Source}.", source);
        }
    }

    private int? ResolvePersonId(string name)
    {
        if (_personIds.TryGetValue(name, out int id))
            return id;

        RefreshPersonIds();

        return _personIds.TryGetValue(name, out id) ? id : null;
    }

    private void RefreshPersonIds()
    {
        try
        {
            foreach (var person in _database.GetPersons())
                _personIds[person.Name] = person.Id;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not refresh the person-id cache.");
        }
    }

    private void SaveHealth(string cameraName, bool online, double? fps = null)
    {
        try
        {
            _database.SaveDeviceHealth(new DeviceHealth
            {
                DeviceId = cameraName,
                DeviceType = "Camera",
                IsOnline = online,
                Fps = fps,
                LastSeenUtc = DateTime.UtcNow
            });
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not save device health.");
        }
    }

    /// <summary>
    /// Diagnostic: saves the detected plate crop with the OCR read and
    /// score in the filename (Data\plates). Real-camera samples are the
    /// raw material for tuning the OCR on Pakistani plates - replay a
    /// collected folder with --anpr-test.
    /// </summary>
    private void SavePlateCrop(Mat frame, PlateResult plate, string cameraName, DateTime utc)
    {
        try
        {
            // 10% margin for context, clamped to the frame bounds.
            int marginX = plate.Box.Width / 10;
            int marginY = plate.Box.Height / 10;

            int x = Math.Max(plate.Box.X - marginX, 0);
            int y = Math.Max(plate.Box.Y - marginY, 0);
            int right = Math.Min(plate.Box.X + plate.Box.Width + marginX, frame.Width);
            int bottom = Math.Min(plate.Box.Y + plate.Box.Height + marginY, frame.Height);

            if (right - x <= 0 || bottom - y <= 0)
                return;

            Directory.CreateDirectory(_plateCropDir);

            string score = plate.Score.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
            string file = Path.Combine(
                _plateCropDir,
                $"plate_{Sanitize(cameraName)}_{utc:yyyyMMdd_HHmmss_fff}_{Sanitize(plate.Text)}_{score}.jpg");

            using var crop = new Mat(frame, new Rect(x, y, right - x, bottom - y)).Clone();
            Cv2.ImWrite(file, crop);

            _logger.LogInformation("Plate crop saved: {File}", Path.GetFileName(file));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to save plate crop.");
        }
    }

    private string? SaveMatchSnapshot(
        Mat frame,
        FaceRect faceBox,
        DateTime utc,
        string cameraName,
        string identity)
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
                $"match_{Sanitize(cameraName)}_{utc:yyyyMMdd_HHmmss_fff}_{Sanitize(identity)}.jpg";
            string file = Path.Combine(_snapshotDir, name);

            using var crop = new Mat(frame, new Rect(x, y, right - x, bottom - y)).Clone();
            Cv2.ImWrite(file, crop);

            _logger.LogInformation("Known face match snapshot saved: {File}", file);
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

            string name = $"unknown_{Sanitize(cameraName)}_{utc:yyyyMMdd_HHmmss_fff}.jpg";
            string file = Path.Combine(_snapshotDir, name);

            using var crop = new Mat(frame, new Rect(x, y, right - x, bottom - y)).Clone();
            Cv2.ImWrite(file, crop);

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
    /// Hides the password portion of an rtsp://user:pass@host URL for
    /// log output - camera credentials should not sit in plain text
    /// in the log files of a security product.
    /// </summary>
    private static string MaskSource(string source)
    {
        int schemeEnd = source.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0) return source;

        int at = source.IndexOf('@', schemeEnd + 3);
        if (at < 0) return source;

        int colon = source.IndexOf(':', schemeEnd + 3);
        if (colon < 0 || colon > at) return source;

        return source[..(colon + 1)] + "****" + source[at..];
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
