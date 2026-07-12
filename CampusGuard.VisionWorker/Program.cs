using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Enrollment;
using CampusGuard.VisionWorker.HostedServices;
using CampusGuard.VisionWorker.Pipeline;
using CampusGuard.VisionWorker.Clips;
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

    var builder = Host.CreateApplicationBuilder(args);

    // Enrollment mode:
    //   dotnet run --project CampusGuard.VisionWorker -- --enroll "Person Name"
    string? enrollName = null;
    for (int i = 0; i < args.Length - 1; i++)
    {
        if (string.Equals(args[i], "--enroll", StringComparison.OrdinalIgnoreCase))
            enrollName = args[i + 1];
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

    // Register CampusGuard Core & Infrastructure Services (configurable via appsettings.json)
    builder.Services.AddApplicationServices();
    builder.Services.AddInfrastructureServices(builder.Configuration);

    // Per-camera recognition stabilization state
    // (identity hold, confirmed-Unknown, cooldowns, demotion).
    builder.Services.AddSingleton<RecognitionStabilizer>();
    builder.Services.AddSingleton<ClipService>();
    builder.Services.AddSingleton<LiveEventBroadcaster>();

    builder.Services.AddSingleton<EnrollmentCapture>();

    if (enrollName == null)
        builder.Services.AddHostedService<CameraWorker>();

    var host = builder.Build();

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
