using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CampusGuard.Core.Configuration;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Evaluation;
using CampusGuard.VisionWorker.HostedServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CampusGuard.VisionWorker.Diagnostics;

/// <summary>The --face-eval* command line.</summary>
public sealed record FaceEvalCommand(string? Dataset, string? ValidateDataset, string? ConfigFile, string Label, string? Compare = null)
{
    /// <summary>The only comparison there is: track fusion off and on (REC-1 R4).</summary>
    public const string CompareFusion = "fusion";

    public bool IsEvaluation => Dataset != null;

    public static FaceEvalCommand? Parse(string[] args)
    {
        string? dataset = null, validate = null, config = null, label = null, compare = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--face-eval", StringComparison.OrdinalIgnoreCase)) dataset = args[i + 1];
            else if (string.Equals(args[i], "--face-eval-validate", StringComparison.OrdinalIgnoreCase)) validate = args[i + 1];
            else if (string.Equals(args[i], "--face-eval-config", StringComparison.OrdinalIgnoreCase)) config = args[i + 1];
            else if (string.Equals(args[i], "--face-eval-label", StringComparison.OrdinalIgnoreCase)) label = args[i + 1];
            else if (string.Equals(args[i], "--face-eval-compare", StringComparison.OrdinalIgnoreCase)) compare = args[i + 1];
        }
        return dataset == null && validate == null ? null : new FaceEvalCommand(dataset, validate, config, label ?? "run", compare);
    }
}

/// <summary>A prepared run: its folders, decided before logging starts.</summary>
public sealed record FaceEvalPrepared(string Dataset, string RunFolder, string WorkFolder, string ModelName, string Label, DateTime StartedUtc,
    bool CompareFusion = false);

/// <summary>
/// REC-1 R3 evaluation mode of the Worker (Annex B):
///   --face-eval-validate &lt;dataset&gt;    checks the manifests, no host, no database
///   --face-eval &lt;dataset&gt; [--face-eval-config &lt;json&gt;] [--face-eval-label &lt;text&gt;] [--face-eval-compare fusion]
/// --face-eval-compare fusion (REC-1 R4) plays the dataset twice on one
/// gallery, with RecognitionSettings:TrackFusionEnabled off and then on, and
/// writes both reports and a side-by-side comparison.
/// The run uses the Worker's own service container with these overrides
/// only: its own fresh SQLite database and Enroll folder inside the run's work
/// folder, mock hardware, no hub, no e-mail, no Event Log, no retention, no
/// clips, no camera loop. Output: D:\CampusGuardData\Eval\Reports\&lt;run&gt;\.
/// </summary>
public static class FaceEvalRunner
{
    public const string ModelLabel = "sface2021dec";

    private static readonly string[] ModelFiles =
    {
        "yunet.onnx", "face_recognition_sface_2021dec.onnx",
        "minifasnet_v2_scale2_7_80x80.onnx", "minifasnet_v1se_scale4_0_80x80.onnx"
    };

    /// <summary>Checks a dataset; prints codes and counts only. No host is built.</summary>
    public static int Validate(IConfiguration configuration, string datasetPath, TextWriter output)
    {
        var guard = Guard(configuration);
        if (!guard.IsAllowed(datasetPath, out string reason))
        {
            output.WriteLine($"Refused: {reason}");
            return 2;
        }

        var dataset = EvalDataset.Load(datasetPath);
        output.WriteLine($"Dataset {Path.GetFileName(dataset.Root)}: {dataset.Subjects.Count} subjects " +
                         $"({dataset.Subjects.Count(s => s.Enrolled && !s.Withdrawn)} S, {dataset.Subjects.Count(s => !s.Enrolled && !s.Withdrawn)} U, " +
                         $"{dataset.Subjects.Count(s => s.Withdrawn)} withdrawn), {dataset.Cameras.Count} cameras, " +
                         $"{dataset.Enroll.Count} enrollment photos, {dataset.Clips.Count} clips, {dataset.Segments.Count} segments.");
        foreach (string error in dataset.Errors) output.WriteLine($"ERROR   {error}");
        foreach (string warning in dataset.Warnings) output.WriteLine($"WARNING {warning}");
        if (dataset.FilesToDelete.Count > 0)
        {
            output.WriteLine("Files of withdrawn subjects (the project lead deletes them):");
            foreach (string file in dataset.FilesToDelete) output.WriteLine($"  {file}");
        }
        output.WriteLine(dataset.IsValid ? "Dataset is valid." : $"Dataset has {dataset.Errors.Count} error(s).");
        return dataset.IsValid ? 0 : 2;
    }

    /// <summary>
    /// Decides the run folder and points the Worker's configuration at it.
    /// Called before logging, so even the log files land in the run's work folder.
    /// </summary>
    public static bool TryPrepare(ConfigurationManager configuration, FaceEvalCommand command,
        out FaceEvalPrepared? prepared, out string error)
    {
        prepared = null;
        if (command.Compare != null && !string.Equals(command.Compare, FaceEvalCommand.CompareFusion, StringComparison.OrdinalIgnoreCase))
        {
            error = "Unknown --face-eval-compare value. The only comparison is: fusion.";
            return false;
        }

        var guard = Guard(configuration);
        if (!guard.IsAllowed(command.Dataset!, out string reason))
        {
            error = $"Refused dataset: {reason}";
            return false;
        }

        if (command.ConfigFile != null)
        {
            string config = Path.GetFullPath(command.ConfigFile);
            if (!File.Exists(config))
            {
                error = "The --face-eval-config file does not exist.";
                return false;
            }
            configuration.AddJsonFile(config, optional: false, reloadOnChange: false);
        }

        string model = FaceEvalReport.Safe(configuration["Evaluation:ModelLabel"] ?? ModelLabel);
        DateTime started = DateTime.UtcNow;
        string name = $"{started:yyyyMMdd-HHmmss}-{model}-{FaceEvalReport.Safe(command.Label)}";
        string runFolder = Path.Combine(guard.Root, "Reports", name);
        if (!guard.IsAllowed(runFolder, out reason))
        {
            error = $"Refused output folder: {reason}";
            return false;
        }
        if (Directory.Exists(runFolder))
        {
            error = "The run folder already exists.";
            return false;
        }

        string work = Path.Combine(runFolder, "work");
        foreach (string folder in new[] { "Data", "Enroll", "Keys" })
            Directory.CreateDirectory(Path.Combine(work, folder));

        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["RecognitionSettings:DatabasePath"] = Path.Combine(work, "Data", "facerec.db"),
            ["RecognitionSettings:EnrollPath"] = Path.Combine(work, "Enroll"),
            ["RecognitionSettings:ClipsEnabled"] = "false",
            ["UseMockDatabase"] = "false",
            ["UsePostgres"] = "false",
            ["UseMockHardware"] = "true",
            ["UseMockSimulator"] = "false",
            ["AlertSettings:Email:Enabled"] = "false",
            ["AlertSettings:EventLogSource"] = "",
            ["Retention:Enabled"] = "false",
            ["BroadcastSettings:EventHubUrl"] = "",
            ["BroadcastSettings:EventHubKey"] = "",
            ["BroadcastSettings:EventHubKeyFile"] = "",
            ["DataProtection:KeyRingPath"] = Path.Combine(work, "Keys"),
        });

        prepared = new FaceEvalPrepared(Path.GetFullPath(command.Dataset!), runFolder, work, model, command.Label, started,
            command.Compare != null);
        error = "";
        return true;
    }

    public static async Task<int> RunAsync(IServiceProvider services, IConfiguration configuration, FaceEvalPrepared run, TextWriter output)
    {
        var dataset = EvalDataset.Load(run.Dataset);
        if (!dataset.IsValid)
        {
            output.WriteLine($"The dataset has {dataset.Errors.Count} error(s): run --face-eval-validate first.");
            return 2;
        }

        var recognition = services.GetRequiredService<IOptions<RecognitionSettings>>().Value;
        var matching = services.GetRequiredService<IOptions<RecognitionOptions>>().Value;
        var camera = services.GetRequiredService<IOptions<CameraSettings>>().Value;

        var cameraNames = configuration.GetSection("Evaluation:CameraNames").GetChildren()
            .Where(c => !string.IsNullOrWhiteSpace(c.Value))
            .ToDictionary(c => c.Key, c => c.Value!, StringComparer.OrdinalIgnoreCase);
        var enrollSets = ReadList(configuration, "Evaluation:EnrollSets");

        var clock = Stopwatch.StartNew();
        using var worker = ActivatorUtilities.CreateInstance<CameraWorker>(services);
        var session = new FaceEvalSession(
            worker,
            services.GetRequiredService<IFaceGallery>(),
            services.GetRequiredService<IFaceDatabase>(),
            () => services.GetRequiredService<IFaceDetector>(),
            services.GetRequiredService<IFaceAligner>(),
            clip => new OpenCvClipFrameSource(dataset.FullPath(clip.File)),
            new FaceEvalSessionOptions
            {
                EnrollRoot = recognition.EnrollPath,
                FrameIntervalMs = camera.FrameIntervalMs,
                CameraNames = cameraNames,
                EnrollSets = enrollSets,
                StartUtc = new DateTime(run.StartedUtc.Year, run.StartedUtc.Month, run.StartedUtc.Day, 0, 0, 0, DateTimeKind.Utc).AddDays(-30)
            },
            message => output.WriteLine(message));

        var analysisOptions = new FaceEvalAnalysisOptions
        {
            Threshold = matching.MatchThreshold,
            Margin = matching.MatchMargin,
            ReviewThreshold = matching.ReviewThreshold,
            MinFaceSizePx = recognition.MinFaceSizePx,
            StressMaxProbes = configuration.GetValue("Evaluation:StressMaxProbes", 2000)
        };
        string commit = Commit();
        var models = ModelHashes();
        string Header(string title, EvalRunData data, string fusion) =>
            $"# {title}: {Path.GetFileName(run.RunFolder)}\r\n\r\n" +
            $"Dataset `{Path.GetFileName(dataset.Root)}`, model `{run.ModelName}`, commit `{commit}`, started {run.StartedUtc:yyyy-MM-dd HH:mm} UTC. " +
            $"{data.Clips.Count} clips, {data.Clips.Sum(c => c.Frames)} frames at {camera.FrameIntervalMs} ms (video time), " +
            $"processing {data.PlayTime.TotalMinutes:F1} min. Enrollment sets: {(enrollSets.Count == 0 ? "all" : string.Join(", ", enrollSets))}. " +
            $"Track fusion: {fusion}.";
        string FusionText(bool on) => on
            ? $"on (up to {recognition.TrackFusionMaxFrames} frames over {recognition.TrackFusionWindowSeconds.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} s, from {recognition.TrackFusionMinFrames} frames)"
            : "off";

        if (run.CompareFusion)
        {
            // REC-1 R4: one gallery, two passes; only the flag changes between them.
            bool configured = recognition.TrackFusionEnabled;
            IReadOnlyList<EvalRunData> passes;
            try
            {
                passes = await session.RunPassesAsync(dataset, new Action?[]
                {
                    () => { recognition.TrackFusionEnabled = false; output.WriteLine("Pass 1 of 2: track fusion off."); },
                    () => { recognition.TrackFusionEnabled = true; output.WriteLine("Pass 2 of 2: track fusion on."); }
                });
            }
            finally
            {
                recognition.TrackFusionEnabled = configured;
            }

            var off = FaceEvalAnalysis.Compute(passes[0], analysisOptions);
            var on = FaceEvalAnalysis.Compute(passes[1], analysisOptions);
            FaceEvalReport.Write(off, Path.Combine(run.RunFolder, FusionOffFolder), run.ModelName, Header("Face recognition evaluation", passes[0], FusionText(false)));
            FaceEvalReport.Write(on, Path.Combine(run.RunFolder, FusionOnFolder), run.ModelName, Header("Face recognition evaluation", passes[1], FusionText(true)));
            FaceEvalComparison.Compute("fusion off", off, "fusion on", on)
                .Write(run.RunFolder, Header("Track fusion comparison", passes[0], "off, then " + FusionText(true)));
            WriteEffectiveConfig(run, dataset, recognition, matching, camera, enrollSets, cameraNames, commit, models, "compared: off and on");
        }
        else
        {
            var data = await session.RunAsync(dataset);
            var analysis = FaceEvalAnalysis.Compute(data, analysisOptions);
            FaceEvalReport.Write(analysis, run.RunFolder, run.ModelName,
                Header("Face recognition evaluation", data, FusionText(recognition.TrackFusionEnabled)));
            WriteEffectiveConfig(run, dataset, recognition, matching, camera, enrollSets, cameraNames, commit, models,
                recognition.TrackFusionEnabled ? "on" : "off");
        }

        output.WriteLine($"Report written: {run.RunFolder} ({clock.Elapsed.TotalMinutes:F1} min)");
        return 0;
    }

    public const string FusionOffFolder = "fusion-off";
    public const string FusionOnFolder = "fusion-on";

    private static void WriteEffectiveConfig(FaceEvalPrepared run, EvalDataset dataset, RecognitionSettings r, RecognitionOptions m,
        CameraSettings c, IReadOnlyCollection<string> enrollSets, IReadOnlyDictionary<string, string> cameraNames,
        string commit, IReadOnlyDictionary<string, string> models, string trackFusion)
    {
        var config = new
        {
            run = Path.GetFileName(run.RunFolder),
            dataset = Path.GetFileName(dataset.Root),
            label = run.Label,
            startedUtc = run.StartedUtc,
            commit,
            model = run.ModelName,
            modelSha256 = models,
            matching = new { m.MatchThreshold, m.MatchMargin, m.ReviewThreshold },
            gates = new
            {
                r.MinFaceSizePx, r.MinDetectionScore, r.MinAlignedSharpness, r.FaceDetectionMaxSidePx,
                r.CameraFaceDetectionMaxSidePx
            },
            stabilizer = new { r.KnownConfirmFrames, r.IdentityHoldSeconds, r.UnknownConfirmSeconds, r.EventCooldownSeconds },
            trackFusion = new { state = trackFusion, r.TrackFusionMaxFrames, r.TrackFusionWindowSeconds, r.TrackFusionMinFrames },
            liveness = new { r.LivenessEnabled, r.LivenessMode, r.LivenessThreshold, r.LivenessMinFacePx },
            capture = new { c.FrameIntervalMs, c.MaxCvThreads },
            enrollSets = enrollSets.Count == 0 ? new[] { "all" } : enrollSets.ToArray(),
            cameraNames
        };
        File.WriteAllText(Path.Combine(run.RunFolder, "config-effective.json"),
            JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
    }

    private static Dictionary<string, string> ModelHashes()
    {
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string file in ModelFiles)
        {
            string path = Path.Combine(AppContext.BaseDirectory, "AI", file);
            if (!File.Exists(path)) { hashes[file] = "missing"; continue; }
            using var stream = File.OpenRead(path);
            hashes[file] = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }
        return hashes;
    }

    private static string Commit()
    {
        string? version = typeof(FaceEvalRunner).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        int plus = version?.IndexOf('+') ?? -1;
        return plus >= 0 ? version![(plus + 1)..] : "unknown";
    }

    private static List<string> ReadList(IConfiguration configuration, string key)
    {
        var section = configuration.GetSection(key);
        var values = section.GetChildren().Select(c => c.Value).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()).ToList();
        if (!string.IsNullOrWhiteSpace(section.Value))
            values.AddRange(section.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return values.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static EvalPathGuard Guard(IConfiguration configuration)
    {
        string? database = configuration["RecognitionSettings:DatabasePath"];
        string? liveData = string.IsNullOrWhiteSpace(database) ? null : Path.GetDirectoryName(Path.GetFullPath(database));
        return new EvalPathGuard(configuration["Evaluation:Root"], liveData);
    }
}
