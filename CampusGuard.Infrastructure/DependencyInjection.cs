using CampusGuard.Core.Application.Persons.Commands;
using CampusGuard.Core.Configuration;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Hardware;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.AI;
using CampusGuard.Infrastructure.Hardware;
using CampusGuard.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;

namespace CampusGuard.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructureServices(this IServiceCollection services, IConfiguration configuration)
    {
        // Options shared with Core/Infrastructure consumers (the gallery),
        // bound from the same section the VisionWorker uses.
        services.Configure<RecognitionOptions>(
            configuration.GetSection(RecognitionOptions.SectionName));

        // 1. Database (Mock vs SQLite vs PostgreSQL). SQLite is the pilot
        //    default; Postgres opt-in with a connection string supplied
        //    via configuration or environment, never hardcoded here.
        string dbPath = configuration["RecognitionSettings:DatabasePath"] ?? "Data/facerec.db";
        bool useMockDb = string.Equals(configuration["UseMockDatabase"], "true", StringComparison.OrdinalIgnoreCase);
        bool usePostgres = string.Equals(configuration["UsePostgres"], "true", StringComparison.OrdinalIgnoreCase);
        string pgConnectionString = configuration.GetConnectionString("DefaultConnection") ?? "";

        if (useMockDb)
        {
            services.AddSingleton<IFaceDatabase, MockFaceDatabase>();
        }
        else if (usePostgres && !string.IsNullOrEmpty(pgConnectionString))
        {
            services.AddSingleton<IFaceDatabase>(sp =>
                new PostgreSqlFaceDatabase(sp.GetRequiredService<ILogger<PostgreSqlFaceDatabase>>(), pgConnectionString));
        }
        else
        {
            services.AddSingleton<IFaceDatabase>(sp =>
                new SqliteFaceDatabase(sp.GetRequiredService<ILogger<SqliteFaceDatabase>>(), dbPath));
        }

        // 2. Hardware registry. Cameras are NOT hardcoded here in real
        //    mode - the VisionWorker creates camera adapters from its
        //    MultiCamera/CameraSettings configuration. The registry keeps
        //    door/RFID adapters (mocks until real gateways arrive) so the
        //    access-decision handler can trigger doors.
        var registry = new MockHardwareRegistry();
        bool useMockHardware = string.Equals(configuration["UseMockHardware"], "true", StringComparison.OrdinalIgnoreCase);

        if (useMockHardware)
        {
            var cam1 = new MockCameraAdapter("Cam_Gate_1", "Main Entrance Camera");
            var cam2 = new MockCameraAdapter("Cam_Office_2", "VC Office Camera");
            _ = cam1.ConnectAsync("rtsp://mock/gate1");
            _ = cam2.ConnectAsync("rtsp://mock/office2");
            registry.RegisterAdapter(cam1);
            registry.RegisterAdapter(cam2);
        }

        registry.RegisterAdapter(new MockRfidReaderAdapter("Rfid_Gate_1", "Main RFID Gate Scanner"));
        registry.RegisterAdapter(new MockDoorControllerAdapter("Door_Cam_Gate_1", "Main Gate Lock Relay"));

        services.AddSingleton<IHardwareRegistry>(registry);

        // 3. AI services. In real mode the gallery is the REAL
        //    OpenCvFaceGallery (Enroll folder + database cache); the
        //    embedder is a locked singleton so one SFace network serves
        //    every pipeline; detectors are transient because
        //    FaceDetectorYN is not thread-safe (one per consumer).
        bool useMockAi = string.Equals(configuration["UseMockAI"], "true", StringComparison.OrdinalIgnoreCase);

        if (useMockAi)
        {
            services.AddTransient<IFaceDetector, MockFaceDetector>();
            services.AddTransient<IFaceAligner, MockFaceAligner>();
            services.AddTransient<IFaceEmbedder, MockFaceEmbedder>();
            services.AddSingleton<IFaceGallery, MockFaceGallery>();
            services.AddTransient<ILivenessDetector, MockLivenessDetector>();
        }
        else
        {
            services.AddTransient<IFaceDetector, OpenCvFaceDetector>();
            services.AddSingleton<IFaceAligner, OpenCvFaceAligner>();
            services.AddSingleton<IFaceEmbedder, OpenCvFaceEmbedder>();
            services.AddSingleton<IFaceGallery, OpenCvFaceGallery>();
            // Passive PAD: one locked net pair serves every camera
            // consumer (same singleton reasoning as the embedder).
            // Fail-safe: missing model files disable it and events
            // record liveness as not-checked - the pipeline never dies
            // over anti-spoofing.
            services.AddSingleton<ILivenessDetector, OpenCvLivenessDetector>();
        }

        // R2: dashboard enrollment screening (uses the AI services above;
        // degrades honestly when the models are absent in a process).
        // Core handlers stay framework-light, so the bound options VALUE is
        // also exposed directly for constructor injection.
        services.AddSingleton<IEnrollmentScreeningService, EnrollmentScreeningService>();
        services.AddSingleton(sp =>
            sp.GetRequiredService<IOptions<RecognitionOptions>>().Value);

        services.AddTransient<IRtspValidator, RtspValidator>();
        services.AddTransient<IOnvifService, OnvifService>();

        return services;
    }
}
