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
using Serilog;
using CampusGuard.Core;
using CampusGuard.Infrastructure;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .WriteTo.File(
        Path.Combine(AppContext.BaseDirectory, "logs", "worker-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 14)
    .CreateLogger();

try
{
    Log.Information("Starting Face Recognition Worker...");

    // ContentRootPath otherwise defaults to the LAUNCHING SHELL's
    // working directory, not this binary's own folder - so
    // `dotnet run --project CampusGuard.VisionWorker` invoked from the
    // solution root would silently look for appsettings.json AT THE
    // SOLUTION ROOT and find nothing, loading zero JSON settings (no
    // error - the JSON provider is optional). Pinning ContentRootPath
    // to AppContext.BaseDirectory makes config loading identical no
    // matter where the process is launched from - which also matters
    // once this runs as a Windows Service, whose working directory is
    // set by the SCM and is not guaranteed to be this folder either.
    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
    {
        Args = args,
        ContentRootPath = AppContext.BaseDirectory
    });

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
    //   dotnet run --project CampusGuard.VisionWorker -- --enroll "Person Name"
    string? enrollName = null;
    string? anprTestFolder = null;
    for (int i = 0; i < args.Length - 1; i++)
    {
        if (string.Equals(args[i], "--enroll", StringComparison.OrdinalIgnoreCase))
            enrollName = args[i + 1];

        if (string.Equals(args[i], "--anpr-test", StringComparison.OrdinalIgnoreCase))
            anprTestFolder = args[i + 1];
    }

    // ANPR engine validation (no host, no cameras, no database):
    //   dotnet run --project CampusGuard.VisionWorker -- --anpr-test "C:\plates"
    if (anprTestFolder != null)
    {
        Environment.ExitCode = AnprTestRunner.Run(anprTestFolder);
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

    builder.Services.Configure<CampusGuard.VisionWorker.Notifications.AlertSettings>(
        builder.Configuration.GetSection(CampusGuard.VisionWorker.Notifications.AlertSettings.SectionName));

    builder.Services.Configure<RetentionSettings>(
        builder.Configuration.GetSection(RetentionSettings.SectionName));

    // Register CampusGuard Core & Infrastructure Services (configurable via appsettings.json)
    builder.Services.AddApplicationServices();
    builder.Services.AddInfrastructureServices(builder.Configuration);

    // ANPR (license-plate) engine - transient like IFaceDetector, since
    // the underlying nets are not thread-safe (one instance per camera
    // consumer). Skipped in mock-AI mode, mirroring the face services.
    bool useMockAiForAnpr = string.Equals(
        builder.Configuration["UseMockAI"], "true", StringComparison.OrdinalIgnoreCase);

    if (!useMockAiForAnpr)
    {
        builder.Services.AddTransient<AnprEngine>(sp =>
        {
            var recognition = sp.GetRequiredService<IOptions<RecognitionSettings>>().Value;
            var anprLogger = sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<AnprEngine>>();

            string aiDir = Path.Combine(AppContext.BaseDirectory, "AI");
            string lpdPath = Path.Combine(aiDir, "license_plate_detection_lpd_yunet_2023mar.onnx");
            string crnnPath = Path.Combine(aiDir, "text_recognition_CRNN_EN_2021sep.onnx");

            return new AnprEngine(lpdPath, crnnPath, recognition.AnprConfThreshold, anprLogger);
        });
    }

    builder.Services.AddSingleton<PlateWatchlistService>();

    // Per-camera recognition stabilization state
    // (identity hold, confirmed-Unknown, cooldowns, demotion).
    builder.Services.AddSingleton<RecognitionStabilizer>();
    builder.Services.AddSingleton<ClipService>();
    builder.Services.AddSingleton<LiveEventBroadcaster>();
    builder.Services.AddSingleton<CampusGuard.VisionWorker.Notifications.INotificationChannel,
        CampusGuard.VisionWorker.Notifications.EmailNotificationChannel>();
    builder.Services.AddSingleton<CampusGuard.VisionWorker.Notifications.AlertNotificationService>();

    builder.Services.AddSingleton<EnrollmentCapture>();

    if (enrollName == null)
    {
        builder.Services.AddHostedService<CameraWorker>();

        // Storage retention: prunes old snapshots (unknown_/match_/plate_)
        // and evidence clips on a schedule so the data folder cannot grow
        // unbounded. Normal mode only - never during --enroll.
        builder.Services.AddHostedService<CampusGuard.VisionWorker.Retention.RetentionService>();

        // Alert outbox retry: re-sends notifications that failed a
        // transient SMTP error, so an email is never lost to a blip.
        builder.Services.AddHostedService<CampusGuard.VisionWorker.HostedServices.AlertRetryService>();
    }

    var host = builder.Build();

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

    if (enrollName != null)
    {
        var capture = host.Services.GetRequiredService<EnrollmentCapture>();
        Environment.ExitCode = capture.Run(enrollName);
    }
    else
    {
        host.Run();
    }
}
catch (Exception ex)
{
    Log.Fatal(ex, "Application terminated unexpectedly.");
}
finally
{
    Log.CloseAndFlush();
}
