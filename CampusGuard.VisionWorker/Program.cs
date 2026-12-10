using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Enrollment;
using CampusGuard.VisionWorker.HostedServices;
using CampusGuard.VisionWorker.Pipeline;
using CampusGuard.VisionWorker.Clips;
using CampusGuard.VisionWorker.Diagnostics;
using CampusGuard.VisionWorker.Plates;
using CampusGuard.Infrastructure.AI.Anpr;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using CampusGuard.Core;
using CampusGuard.Infrastructure;
using CampusGuard.Infrastructure.Diagnostics;

// ContentRootPath otherwise defaults to the launching shell's working
// directory. Pin it before logging/configuration so service and console
// launches resolve the same appsettings and shared diagnostic directory.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});

// OPS-2 D3: deployment settings from --runtime-config <worker.json>, added last so
// they win. A missing or refused file stops the Worker (exit code 1) before it
// logs, opens the database or touches a camera.
if (!CampusGuard.Infrastructure.Hosting.RuntimeConfigFile.TryAdd(
        builder.Configuration, args, out string? runtimeConfigPath, out string? runtimeConfigError))
{
    Console.Error.WriteLine(runtimeConfigError);
    Environment.ExitCode = CampusGuard.Infrastructure.Hosting.HostFaultExitCode.FaultExitCode;
    return;
}

// REC-1 R3: face evaluation mode (Annex B). Validation needs no host and no
// log file; a run points the configuration at its own work folder under
// D:\CampusGuardData\Eval\Reports BEFORE logging starts.
var faceEval = FaceEvalCommand.Parse(args);
FaceEvalPrepared? faceEvalRun = null;
if (faceEval is { IsEvaluation: false })
{
    Environment.ExitCode = FaceEvalRunner.Validate(builder.Configuration, faceEval.ValidateDataset!, Console.Out);
    return;
}

if (faceEval is { IsEvaluation: true } &&
    !FaceEvalRunner.TryPrepare(builder.Configuration, faceEval, out faceEvalRun, out string faceEvalError))
{
    Console.Error.WriteLine(faceEvalError);
    Environment.ExitCode = 2;
    return;
}

// TRIAL-1: with PathGuard:Root set (the trial kit), every path the Worker uses must
// resolve inside that folder; otherwise it stops here, before it logs, opens the
// database or touches a camera. Off (no setting) for the KUST pilot.
var pathGuardProblems = CampusGuard.Infrastructure.Hosting.PathGuard.Check(
    builder.Configuration, CampusGuard.Infrastructure.Hosting.PathGuard.HostKind.Worker);
if (pathGuardProblems.Count > 0)
{
    Console.Error.WriteLine("Refusing to start (PathGuard): " + string.Join(" ", pathGuardProblems));
    Environment.ExitCode = CampusGuard.Infrastructure.Hosting.HostFaultExitCode.FaultExitCode;
    return;
}

string diagnosticLogDirectory = DiagnosticLogPath.ResolveSharedDirectory(
    builder.Configuration["RecognitionSettings:DatabasePath"]);

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .WriteTo.File(
        Path.Combine(diagnosticLogDirectory, "worker-.log"),
        rollingInterval: RollingInterval.Day,
        // SEC-1: keep 90 days of worker logs by age (not a file count).
        retainedFileCountLimit: null,
        retainedFileTimeLimit: DiagnosticLogPath.DefaultRetention,
        outputTemplate: "{Timestamp:yyyy-MM-ddTHH:mm:ss.fffzzz} [{Level:u3}] [VisionWorker] [{SourceContext}] {Message:lj}{NewLine}{Exception}")
    .CreateLogger();

try
{
    Log.Information("Starting Face Recognition Worker. Diagnostic logs: {Directory}", diagnosticLogDirectory);
    if (runtimeConfigPath is not null)
        Log.Information("Runtime config: {Path}", runtimeConfigPath);

    // Issue #1 (RTSP bad cseq): install OPENCV_FFMPEG_CAPTURE_OPTIONS for
    // this process EXACTLY ONCE, before any code path can open a
    // VideoCapture (camera producers, --enroll, RTSP validation).
    // Precedence: a pre-set machine/launcher environment variable wins,
    // then the optional CameraSettings:FfmpegCaptureOptions value from
    // appsettings.json, then the built-in diagnostic default
    // (rtsp_transport;tcp|timeout;5000000|buffer_size;1048576).
    CampusGuard.Infrastructure.Hardware.FfmpegCaptureDefaults.Configure(
        builder.Configuration["CameraSettings:FfmpegCaptureOptions"]);

    Log.Information(
        "FFmpeg capture options: '{Options}' (source: {OptionsSource}).",
        CampusGuard.Infrastructure.Hardware.FfmpegCaptureDefaults.AppliedOptions,
        CampusGuard.Infrastructure.Hardware.FfmpegCaptureDefaults.AppliedSource);

    // Enrollment mode:
    //   dotnet run --project CampusGuard.VisionWorker -- --enroll "registration or unique name"
    //   dotnet run --project CampusGuard.VisionWorker -- --enroll-id 42
    string? enrollReference = null;
    int? enrollPersonId = null;
    string? anprTestFolder = null;
    string? anprBenchmarkFolder = null;
    string? anprBenchmarkManifest = null;
    string? anprBenchmarkOutput = null;
    string? anprPaddleModel = null;
    string? anprPaddleDictionary = null;
    bool anprShadowHealth = args.Any(value => string.Equals(
        value, "--anpr-shadow-health", StringComparison.OrdinalIgnoreCase));
    bool validateHost = args.Any(value => string.Equals(
        value, "--validate-host", StringComparison.OrdinalIgnoreCase));
    for (int i = 0; i < args.Length - 1; i++)
    {
        if (string.Equals(args[i], "--enroll", StringComparison.OrdinalIgnoreCase))
            enrollReference = args[i + 1];

        if (string.Equals(args[i], "--enroll-id", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(args[i + 1], out int parsedPersonId) && parsedPersonId > 0)
        {
            enrollPersonId = parsedPersonId;
        }

        if (string.Equals(args[i], "--anpr-test", StringComparison.OrdinalIgnoreCase))
            anprTestFolder = args[i + 1];

        if (string.Equals(args[i], "--anpr-benchmark", StringComparison.OrdinalIgnoreCase))
            anprBenchmarkFolder = args[i + 1];

        if (string.Equals(args[i], "--anpr-benchmark-manifest", StringComparison.OrdinalIgnoreCase))
            anprBenchmarkManifest = args[i + 1];

        if (string.Equals(args[i], "--anpr-benchmark-output", StringComparison.OrdinalIgnoreCase))
            anprBenchmarkOutput = args[i + 1];

        if (string.Equals(args[i], "--paddle-model", StringComparison.OrdinalIgnoreCase))
            anprPaddleModel = args[i + 1];

        if (string.Equals(args[i], "--paddle-dict", StringComparison.OrdinalIgnoreCase))
            anprPaddleDictionary = args[i + 1];
    }

    // ANPR engine validation (no host, no cameras, no database):
    //   dotnet run --project CampusGuard.VisionWorker -- --anpr-test "C:\plates"
    if (anprTestFolder != null)
    {
        Environment.ExitCode = AnprTestRunner.Run(anprTestFolder);
        return;
    }

    // U20 offline labelled-crop benchmark (no host, cameras or database):
    //   dotnet run --project CampusGuard.VisionWorker -- --anpr-benchmark "C:\plates"
    if (anprBenchmarkFolder != null)
    {
        Environment.ExitCode = AnprBenchmarkRunner.Run(new AnprBenchmarkOptions(
            anprBenchmarkFolder,
            anprBenchmarkManifest,
            anprBenchmarkOutput,
            anprPaddleModel,
            anprPaddleDictionary));
        return;
    }

    // U20.1 model/dictionary/inference health check (no host, cameras or DB):
    //   dotnet run --project CampusGuard.VisionWorker -- --anpr-shadow-health
    if (anprShadowHealth)
    {
        Environment.ExitCode = AnprShadowHealthRunner.Run(
            anprPaddleModel,
            anprPaddleDictionary);
        return;
    }

    // Route all ILogger<T> logging through Serilog (single pipeline).
    builder.Services.AddSerilog();

    // No-op when running as a plain console app. Provides the correct
    // lifetime when the worker is installed as a Windows Service.
    builder.Services.AddWindowsService(options =>
    {
        options.ServiceName = "CampusGuardWorker";
    });

    builder.Services.Configure<CameraSettings>(
        builder.Configuration.GetSection(CameraSettings.SectionName));

    builder.Services.Configure<MultiCameraSettings>(
        builder.Configuration.GetSection(MultiCameraSettings.SectionName));

    builder.Services.Configure<RecognitionSettings>(
        builder.Configuration.GetSection(RecognitionSettings.SectionName));

    // Machine-portable paths: expand env vars and fall back to
    // ProgramData\CampusGuard when the configured drive is absent on
    // this machine (server without D:). One appsettings, every box.
    builder.Services.PostConfigure<RecognitionSettings>(s =>
    {
        s.DatabasePath = CampusGuard.Infrastructure.Common.PortablePath.Resolve(s.DatabasePath);
        s.EnrollPath = CampusGuard.Infrastructure.Common.PortablePath.Resolve(s.EnrollPath);
    });

    builder.Services.Configure<BroadcastSettings>(
        builder.Configuration.GetSection(BroadcastSettings.SectionName));

    // OPS-2c (D8): email, outbox and health alerts, shared with the Web. The
    // Worker is the only host that seeds AlertRules.
    CampusGuard.Infrastructure.Notifications.NotificationServiceCollectionExtensions.AddCampusGuardNotifications(
        builder.Services, builder.Configuration, seedAlertRules: true);

    builder.Services.Configure<RetentionSettings>(
        builder.Configuration.GetSection(RetentionSettings.SectionName));

    // Every Core request handler is registered in both executable hosts.
    // Incident evidence commands depend on a process-local file inspector,
    // so the worker must expose its real database-sibling evidence folders
    // even though those commands are normally initiated from the Web UI.
    builder.Services.AddSingleton<
        CampusGuard.Core.Application.Incidents.IIncidentEvidenceFileStore,
        CampusGuard.VisionWorker.Incidents.WorkerIncidentEvidenceFileStore>();

    // Register CampusGuard Core & Infrastructure Services (configurable via appsettings.json)
    builder.Services.AddApplicationServices();
    // SEC-1: the worker's own background work is the system actor. Commands a
    // signed-in user must send (IAuthorizedRequest) are refused for anyone
    // else; the Web registers the DB-backed account actor instead.
    builder.Services.AddSingleton<
        CampusGuard.Core.Application.Common.ICurrentActor,
        CampusGuard.Core.Application.Common.SystemActor>();
    builder.Services.AddInfrastructureServices(builder.Configuration);
    // SEC-1: the key ring shared with the Web (camera credentials at rest).
    // Production refuses to start without DataProtection:KeyRingPath.
    CampusGuard.Infrastructure.Security.CampusGuardDataProtection.AddCampusGuardDataProtection(
        builder.Services, builder.Configuration, builder.Environment.IsProduction());

    // U20 PP-OCRv6 shadow reader: one shared ONNX Runtime session for all
    // camera consumers. Missing assets never block the production CRNN.
    builder.Services.AddSingleton<IPlateShadowReader>(sp =>
    {
        var recognition = sp.GetRequiredService<IOptions<RecognitionSettings>>().Value;
        var paddleLogger = sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<PaddleOnnxPlateReader>>();

        if (!recognition.AnprPaddleShadowEnabled)
        {
            return new DisabledPlateShadowReader(
                PlateShadowReadStatus.Disabled,
                "PP-OCRv6 shadow",
                "RecognitionSettings:AnprPaddleShadowEnabled is false.");
        }

        string modelPath = Path.IsPathRooted(recognition.AnprPaddleShadowModelPath)
            ? recognition.AnprPaddleShadowModelPath
            : Path.Combine(AppContext.BaseDirectory, recognition.AnprPaddleShadowModelPath);
        string dictionaryPath = Path.IsPathRooted(recognition.AnprPaddleShadowDictionaryPath)
            ? recognition.AnprPaddleShadowDictionaryPath
            : Path.Combine(AppContext.BaseDirectory, recognition.AnprPaddleShadowDictionaryPath);

        if (!File.Exists(modelPath))
        {
            paddleLogger.LogWarning(
                "ANPR SHADOW disabled: PP-OCRv6 ONNX model is missing at {Path}. Production CRNN remains authoritative.",
                modelPath);
            return new DisabledPlateShadowReader(
                PlateShadowReadStatus.ModelMissing,
                Path.GetFileNameWithoutExtension(modelPath),
                modelPath);
        }

        if (!File.Exists(dictionaryPath))
        {
            paddleLogger.LogWarning(
                "ANPR SHADOW disabled: recognition dictionary is missing at {Path}. Production CRNN remains authoritative.",
                dictionaryPath);
            return new DisabledPlateShadowReader(
                PlateShadowReadStatus.DictionaryMissing,
                Path.GetFileNameWithoutExtension(modelPath),
                dictionaryPath);
        }

        try
        {
            return new PaddleOnnxPlateReader(
                modelPath,
                dictionaryPath,
                recognition.AnprPaddleShadowInputHeight,
                recognition.AnprPaddleShadowMaxWidth,
                recognition.AnprPaddleShadowIntraOpThreads,
                paddleLogger,
                recognition.AnprPaddleShadowPreprocessingEnsembleEnabled,
                recognition.AnprPaddleShadowEnsembleMinimumVotes,
                recognition.AnprPaddleShadowEnsembleMinimumAverageConfidence,
                recognition.AnprPaddleShadowEnsembleRequireLetterAndDigit);
        }
        catch (Exception ex)
        {
            paddleLogger.LogError(
                ex,
                "ANPR SHADOW model could not be initialized; production CRNN remains authoritative.");
            return new DisabledPlateShadowReader(
                PlateShadowReadStatus.InferenceFailed,
                Path.GetFileNameWithoutExtension(modelPath),
                ex.Message);
        }
    });

    // ANPR (license-plate) engine - transient like IFaceDetector, since
    // the detector/current CRNN nets are not thread-safe. The shared Paddle
    // reader is diagnostic-only and is never disposed by AnprEngine.
    bool useMockAiForAnpr = string.Equals(
        builder.Configuration["UseMockAI"], "true", StringComparison.OrdinalIgnoreCase);

    if (!useMockAiForAnpr)
    {
        builder.Services.AddTransient<AnprEngine>(sp =>
        {
            var recognition = sp.GetRequiredService<IOptions<RecognitionSettings>>().Value;
            var anprLogger = sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<AnprEngine>>();
            var shadowReader = sp.GetRequiredService<IPlateShadowReader>();

            string aiDir = Path.Combine(AppContext.BaseDirectory, "AI");
            string lpdPath = Path.Combine(aiDir, "license_plate_detection_lpd_yunet_2023mar.onnx");
            string crnnPath = Path.Combine(aiDir, "text_recognition_CRNN_EN_2021sep.onnx");

            var candidateIntegrity = new PlateCandidateIntegrityOptions(
                Enabled: recognition.AnprCandidateIntegrityEnabled,
                MinimumWidthPixels: recognition.AnprCandidateMinimumWidthPixels,
                MinimumHeightPixels: recognition.AnprCandidateMinimumHeightPixels,
                MaximumWidthRatio: recognition.AnprCandidateMaximumWidthRatio,
                MaximumHeightRatio: recognition.AnprCandidateMaximumHeightRatio,
                MaximumFrameAreaRatio: recognition.AnprCandidateMaximumFrameAreaRatio,
                MinimumAspectRatio: recognition.AnprCandidateMinimumAspectRatio,
                MaximumAspectRatio: recognition.AnprCandidateMaximumAspectRatio,
                MinimumCenterYRatio: recognition.AnprCandidateMinimumCenterYRatio,
                CornerToleranceRatio: recognition.AnprCandidateCornerToleranceRatio,
                MinimumQuadToBoxAreaRatio: recognition.AnprCandidateMinimumQuadToBoxAreaRatio);

            return new AnprEngine(
                lpdPath,
                crnnPath,
                recognition.AnprConfThreshold,
                anprLogger,
                shadowReader,
                candidateIntegrity);
        });
    }

    builder.Services.AddSingleton<AnprShadowAuditWriter>();

    builder.Services.AddSingleton<PlateWatchlistService>();

    // Per-camera recognition stabilization state
    // (identity hold, confirmed-Unknown, cooldowns, demotion).
    builder.Services.AddSingleton<RecognitionStabilizer>();
    builder.Services.AddSingleton<ClipService>();
    builder.Services.AddSingleton<LiveEventBroadcaster>();

    builder.Services.AddSingleton<EnrollmentCapture>();

    bool enrollmentMode = enrollReference != null || enrollPersonId.HasValue;

    // --face-eval runs no hosted service at all: no camera loop, retention,
    // alerts, heartbeats or hub (FaceEvalRunner drives the worker itself).
    if (!enrollmentMode && faceEvalRun == null)
    {
        builder.Services.AddHostedService<CameraWorker>();

        // SEC-1 retention: per-category evidence ages, incident holds, dry
        // run and pointer expiry (RetentionSweeper). Shipped off and in dry
        // run. Normal mode only - never during --enroll/--enroll-id.
        builder.Services.AddHostedService<CampusGuard.VisionWorker.Retention.RetentionService>();

        // Alert outbox retry: re-sends notifications that failed a
        // transient SMTP error, so an email is never lost to a blip.
        builder.Services.AddHostedService<CampusGuard.Infrastructure.Notifications.AlertRetryService>();
        builder.Services.AddHostedService<CampusGuard.VisionWorker.HostedServices.ObservationAlertRecoveryService>();

        // P5a: real service/EventHub heartbeats for the System Health page.
        builder.Services.AddHostedService<CampusGuard.VisionWorker.HostedServices.ServiceHealthHeartbeatService>();
        // OPS-2c: dashboard unreachable (hub down AND /healthz failing).
        builder.Services.AddHostedService<CampusGuard.VisionWorker.HostedServices.DashboardWatchService>();
        builder.Services.AddHostedService<CampusGuard.VisionWorker.HostedServices.AccessCorrelationExpiryService>();
    }

    var host = builder.Build();

    // Startup/CI diagnostic: build and validate the complete dependency graph
    // without starting cameras, retention, notifications or any other hosted
    // service. This catches executable-host DI drift before a live demo.
    if (validateHost)
    {
        Log.Information("VisionWorker host validation passed.");
        host.Dispose();
        return;
    }

    // Contain OpenCV's thread fan-out (the 100%-CPU-on-36-cores fix):
    // tiny DNN models gain nothing from 36 threads - they drown in
    // synchronization overhead instead.
    var camCfg = host.Services.GetRequiredService<IOptions<CameraSettings>>().Value;
    if (camCfg.MaxCvThreads > 0)
    {
        OpenCvSharp.Cv2.SetNumThreads(camCfg.MaxCvThreads);
        Serilog.Log.Information(
            "OpenCV thread pool capped at {Threads} threads (CameraSettings:MaxCvThreads).",
            camCfg.MaxCvThreads);
    }

    if (faceEvalRun != null)
    {
        Environment.ExitCode = await FaceEvalRunner.RunAsync(host.Services, builder.Configuration, faceEvalRun, Console.Out);
        host.Dispose();
        return;
    }

    if (enrollmentMode)
    {
        var capture = host.Services.GetRequiredService<EnrollmentCapture>();
        string reference = enrollReference ?? enrollPersonId!.Value.ToString();
        Environment.ExitCode = capture.Run(reference, enrollPersonId);
    }
    else
    {
        // SEC-1: protect any plain-text camera credentials before the camera
        // loop reads the registry (idempotent; the Web runs it too). A failure
        // is logged and never stops recognition.
        try
        {
            CampusGuard.Infrastructure.Security.CameraCredentialMigration.Run(
                host.Services.GetRequiredService<CampusGuard.Core.Domain.Persistence.IFaceDatabase>(),
                host.Services.GetRequiredService<CampusGuard.Core.Domain.Common.ICameraCredentialProtector>(),
                host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("CampusGuard.CameraCredentials"));
        }
        catch (Exception ex)
        {
            Log.Error("Camera credential migration failed ({ErrorType}); cameras with protected credentials still connect.",
                ex.GetType().Name);
        }

        // OPS-2: a failed background service ends the process with exit code 1
        // (not the graceful 0), so the service manager's restart actions run.
        CampusGuard.Infrastructure.Hosting.HostFaultExitCode.Attach(host);
        host.Run();
    }
}
catch (Exception ex)
{
    // OPS-2: a fatal error must end with a non-zero exit code; with 0 the
    // service manager would treat the stop as normal and never restart.
    Environment.ExitCode = CampusGuard.Infrastructure.Hosting.HostFaultExitCode.FaultExitCode;
    Log.Fatal(ex, "Application terminated unexpectedly (exit code {ExitCode}).", Environment.ExitCode);
}
finally
{
    Log.CloseAndFlush();
}
