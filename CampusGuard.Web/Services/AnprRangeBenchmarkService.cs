using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using CampusGuard.Web.Configuration;
using Microsoft.Extensions.Options;

namespace CampusGuard.Web.Services;

public sealed record AnprRangeSessionInput(
    string Camera,
    string PlateType,
    string GroundTruth,
    double DistanceMeters,
    int ExpectedPasses,
    string Lighting,
    string Weather,
    string Operator,
    string Notes);

public sealed record AnprRangeReadinessAssessment(
    string Status,
    string Message);

public sealed record AnprRangeSessionMetrics(
    int ExpectedPasses,
    int CandidateGroups,
    int ExactReadPasses,
    int WrongReadPasses,
    int NoReadPasses,
    double DetectionRate,
    double ExactReadRate,
    double WrongReadRate,
    int MedianCropWidth,
    int MedianCropHeight,
    double AverageConfidence,
    int ReviewedGroups,
    int FalseCropGroups,
    double? FalseCropRate,
    string TerminalOutcome,
    string ReadinessStatus,
    string ReadinessMessage,
    double DurationSeconds);

public sealed class AnprRangeBenchmarkSession
{
    public required Guid SessionId { get; init; }
    public required Guid RevisionId { get; init; }
    public required DateTime RevisionUtc { get; init; }
    public required string Status { get; init; }
    public required DateTime StartedUtc { get; init; }
    public DateTime? CompletedUtc { get; init; }
    public required string Camera { get; init; }
    public required string PlateType { get; init; }
    public required string GroundTruth { get; init; }
    public required double DistanceMeters { get; init; }
    public required int ExpectedPasses { get; init; }
    public required string Lighting { get; init; }
    public required string Weather { get; init; }
    public required string Operator { get; init; }
    public required string Notes { get; init; }
    public AnprRangeSessionMetrics? Metrics { get; init; }
}

public sealed record AnprDistanceBenchmark(
    double DistanceMeters,
    int CompletedSessions,
    int ExpectedPasses,
    int CandidateGroups,
    int ExactReadPasses,
    int WrongReadPasses,
    int NoReadPasses,
    double DetectionRate,
    double ExactReadRate,
    double WrongReadRate,
    int MedianCropWidth,
    int MedianCropHeight,
    double AverageConfidence,
    double? FalseCropRate,
    string Status,
    string Message,
    DateTime? LastCompletedUtc);

public sealed record AnprReplayEvidence(
    bool Available,
    DateTime? GeneratedUtc,
    string Source,
    int Passed,
    int Total,
    bool RelatedCrnnJitterRetained,
    bool TerminalConsensusCompleted,
    bool MotorcycleTrackIndependent,
    bool UnrelatedVehicleResetPreserved,
    string ReportFileName,
    string Limitation);

public sealed record AnprReadinessDashboard(
    IReadOnlyList<AnprRangeBenchmarkSession> Sessions,
    IReadOnlyList<AnprDistanceBenchmark> Distances,
    AnprReplayEvidence Replay,
    int CompletedSessions,
    int ActiveSessions,
    int TotalExpectedPasses,
    int TotalExactReads,
    double OverallExactReadRate,
    double? OverallFalseCropRate,
    double? RecommendedOperationalRangeMeters,
    string OverallStatus,
    string OverallMessage,
    DateTime GeneratedUtc);

public sealed record AnprRangeExportResult(
    string FileName,
    int Sessions,
    int DistanceBands,
    DateTime GeneratedUtc);

public static class AnprRangeBenchmarkRules
{
    public const string Active = "Active";
    public const string Completed = "Completed";
    public const string Car = "Car";
    public const string Motorcycle = "Motorcycle";

    public static readonly IReadOnlyList<double> StandardDistances = new[] { 3d, 5d, 7d, 10d };
    public static readonly IReadOnlyList<string> PlateTypes = new[] { Car, Motorcycle };
    public static readonly IReadOnlyList<string> LightingOptions = new[]
    {
        "Daylight", "Overcast", "Dusk", "Night", "Indoor"
    };
    public static readonly IReadOnlyList<string> WeatherOptions = new[]
    {
        "Clear", "Cloudy", "Rain", "Dust", "Not applicable"
    };

    public static string NormalizePlate(string? value) =>
        AnprDatasetRules.NormalizePlate(value);

    public static void Validate(AnprRangeSessionInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Camera))
            throw new InvalidOperationException("Select the ANPR camera for this range session.");

        if (!PlateTypes.Contains(input.PlateType, StringComparer.Ordinal))
            throw new InvalidOperationException("Select a supported plate type.");

        string plate = NormalizePlate(input.GroundTruth);
        if (plate.Length is < 4 or > 10 || !AnprDatasetRules.HasLetterAndDigit(plate))
            throw new InvalidOperationException("Enter the verified plate text before starting the session.");

        if (input.DistanceMeters is < 1 or > 50)
            throw new InvalidOperationException("Distance must be between 1 and 50 metres.");

        if (input.ExpectedPasses is < 1 or > 100)
            throw new InvalidOperationException("Expected vehicle passes must be between 1 and 100.");

        if (!LightingOptions.Contains(input.Lighting, StringComparer.Ordinal))
            throw new InvalidOperationException("Select the lighting condition.");

        if (!WeatherOptions.Contains(input.Weather, StringComparer.Ordinal))
            throw new InvalidOperationException("Select the weather condition.");
    }

    public static AnprRangeSessionMetrics CalculateMetrics(
        IEnumerable<AnprDatasetSample> source,
        string groundTruth,
        int expectedPasses,
        string terminalOutcome,
        DateTime startedUtc,
        DateTime completedUtc)
    {
        string truth = NormalizePlate(groundTruth);
        AnprDatasetReviewGroup[] groups = AnprDatasetRules.BuildReviewGroups(source, groupDuplicates: true)
            .ToArray();

        int exactGroups = 0;
        int wrongGroups = 0;
        int reviewedGroups = 0;
        int falseCropGroups = 0;
        var exactWidths = new List<int>();
        var exactHeights = new List<int>();
        var exactConfidences = new List<double>();

        foreach (AnprDatasetReviewGroup group in groups)
        {
            bool exact = group.Samples.Any(sample =>
                string.Equals(NormalizePlate(sample.ShadowText), truth, StringComparison.Ordinal));
            bool nonBlank = group.Samples.Any(sample =>
                NormalizePlate(sample.ShadowText).Length > 0);

            if (exact)
            {
                exactGroups++;
                foreach (AnprDatasetSample sample in group.Samples.Where(sample =>
                             string.Equals(NormalizePlate(sample.ShadowText), truth, StringComparison.Ordinal)))
                {
                    if (sample.CropWidth > 0)
                        exactWidths.Add(sample.CropWidth);
                    if (sample.CropHeight > 0)
                        exactHeights.Add(sample.CropHeight);
                    if (sample.ShadowConfidence > 0)
                        exactConfidences.Add(sample.ShadowConfidence);
                }
            }
            else if (nonBlank)
            {
                wrongGroups++;
            }

            AnprDatasetSample[] reviewed = group.Samples
                .Where(sample => sample.Review != null)
                .ToArray();
            if (reviewed.Length > 0)
            {
                reviewedGroups++;
                if (reviewed.All(sample => AnprDatasetRules.IsFalseDetectorClassification(
                        sample.Review!.Classification)))
                {
                    falseCropGroups++;
                }
            }
        }

        exactGroups = Math.Min(expectedPasses, exactGroups);
        wrongGroups = Math.Min(Math.Max(0, expectedPasses - exactGroups), wrongGroups);
        int noRead = Math.Max(0, expectedPasses - exactGroups - wrongGroups);
        int candidateGroups = groups.Length;
        double detectionRate = expectedPasses <= 0
            ? 0
            : Math.Min(1, (double)candidateGroups / expectedPasses);
        double exactRate = expectedPasses <= 0 ? 0 : (double)exactGroups / expectedPasses;
        double wrongRate = expectedPasses <= 0 ? 0 : (double)wrongGroups / expectedPasses;
        double? falseRate = reviewedGroups == 0
            ? null
            : (double)falseCropGroups / reviewedGroups;

        AnprRangeReadinessAssessment readiness = Assess(
            expectedPasses,
            detectionRate,
            exactRate,
            wrongRate,
            falseRate,
            terminalOutcome);

        return new AnprRangeSessionMetrics(
            expectedPasses,
            candidateGroups,
            exactGroups,
            wrongGroups,
            noRead,
            detectionRate,
            exactRate,
            wrongRate,
            Median(exactWidths),
            Median(exactHeights),
            exactConfidences.Count == 0 ? 0 : exactConfidences.Average(),
            reviewedGroups,
            falseCropGroups,
            falseRate,
            string.IsNullOrWhiteSpace(terminalOutcome) ? "Not observed" : terminalOutcome,
            readiness.Status,
            readiness.Message,
            Math.Max(0, (completedUtc - startedUtc).TotalSeconds));
    }

    public static AnprRangeReadinessAssessment Assess(
        int expectedPasses,
        double detectionRate,
        double exactReadRate,
        double wrongReadRate,
        double? falseCropRate,
        string terminalOutcome)
    {
        if (expectedPasses < 3)
        {
            return new AnprRangeReadinessAssessment(
                "Evidence Pending",
                "Record at least three controlled vehicle passes before assigning operational readiness.");
        }

        if (falseCropRate is > 0.25)
        {
            return new AnprRangeReadinessAssessment(
                "Calibration Required",
                "Human-reviewed false detector crops exceed the 25% calibration threshold.");
        }

        bool terminal = terminalOutcome.Contains("accepted", StringComparison.OrdinalIgnoreCase)
            || terminalOutcome.Contains("promoted", StringComparison.OrdinalIgnoreCase)
            || terminalOutcome.Contains("plate event", StringComparison.OrdinalIgnoreCase);

        if (detectionRate >= 0.90 && exactReadRate >= 0.90 && wrongReadRate <= 0.05 && terminal)
        {
            return new AnprRangeReadinessAssessment(
                "Operational",
                "Controlled evidence meets the provisional operational threshold for this distance.");
        }

        if (detectionRate >= 0.70 && exactReadRate >= 0.70 && wrongReadRate <= 0.20)
        {
            return new AnprRangeReadinessAssessment(
                "Borderline",
                "Reads are usable but require more passes or camera refinement before operational sign-off.");
        }

        return new AnprRangeReadinessAssessment(
            "Too Far",
            "Detection or exact-read evidence is below the minimum range threshold.");
    }

    public static AnprDistanceBenchmark SummarizeDistance(
        double distanceMeters,
        IEnumerable<AnprRangeBenchmarkSession> source)
    {
        AnprRangeBenchmarkSession[] sessions = source
            .Where(session => session.Status == Completed && session.Metrics != null)
            .Where(session => Math.Abs(session.DistanceMeters - distanceMeters) < 0.01)
            .ToArray();

        if (sessions.Length == 0)
        {
            return new AnprDistanceBenchmark(
                distanceMeters, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                0, 0, 0, null,
                "Not Tested",
                "No completed controlled session exists for this distance.",
                null);
        }

        int expected = sessions.Sum(session => session.Metrics!.ExpectedPasses);
        int candidates = sessions.Sum(session => session.Metrics!.CandidateGroups);
        int exact = sessions.Sum(session => session.Metrics!.ExactReadPasses);
        int wrong = sessions.Sum(session => session.Metrics!.WrongReadPasses);
        int noRead = sessions.Sum(session => session.Metrics!.NoReadPasses);
        int reviewed = sessions.Sum(session => session.Metrics!.ReviewedGroups);
        int falseCrops = sessions.Sum(session => session.Metrics!.FalseCropGroups);
        double detectionRate = expected == 0 ? 0 : Math.Min(1, (double)candidates / expected);
        double exactRate = expected == 0 ? 0 : (double)exact / expected;
        double wrongRate = expected == 0 ? 0 : (double)wrong / expected;
        double? falseRate = reviewed == 0 ? null : (double)falseCrops / reviewed;
        string terminal = sessions.Any(session =>
            session.Metrics!.TerminalOutcome.Contains("accepted", StringComparison.OrdinalIgnoreCase))
            ? "Consensus accepted"
            : sessions.Any(session =>
                session.Metrics!.TerminalOutcome.Contains("promoted", StringComparison.OrdinalIgnoreCase))
                ? "Promoted"
                : sessions[^1].Metrics!.TerminalOutcome;

        AnprRangeReadinessAssessment assessment = Assess(
            expected,
            detectionRate,
            exactRate,
            wrongRate,
            falseRate,
            terminal);

        return new AnprDistanceBenchmark(
            distanceMeters,
            sessions.Length,
            expected,
            candidates,
            exact,
            wrong,
            noRead,
            detectionRate,
            exactRate,
            wrongRate,
            Median(sessions.Select(session => session.Metrics!.MedianCropWidth)),
            Median(sessions.Select(session => session.Metrics!.MedianCropHeight)),
            sessions.Average(session => session.Metrics!.AverageConfidence),
            falseRate,
            assessment.Status,
            assessment.Message,
            sessions.Max(session => session.CompletedUtc));
    }

    public static bool IsSafeExportFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name))
            return false;

        return name.StartsWith("campusguard-anpr-readiness-", StringComparison.OrdinalIgnoreCase)
            && (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
    }

    private static int Median(IEnumerable<int> values)
    {
        int[] ordered = values.Where(value => value > 0).OrderBy(value => value).ToArray();
        if (ordered.Length == 0)
            return 0;

        int middle = ordered.Length / 2;
        return ordered.Length % 2 == 1
            ? ordered[middle]
            : (int)Math.Round((ordered[middle - 1] + ordered[middle]) / 2d);
    }
}

public sealed class AnprRangeBenchmarkService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private readonly object _writeGate = new();
    private readonly string _rootDirectory;
    private readonly string _ledgerPath;
    private readonly string _exportDirectory;
    private readonly AnprDatasetReviewService _dataset;
    private readonly SystemLogReaderService _systemLogs;
    private readonly ILogger<AnprRangeBenchmarkService> _logger;

    public AnprRangeBenchmarkService(
        IOptions<DashboardSettings> options,
        AnprDatasetReviewService dataset,
        SystemLogReaderService systemLogs,
        ILogger<AnprRangeBenchmarkService> logger)
    {
        _dataset = dataset;
        _systemLogs = systemLogs;
        _logger = logger;

        string databasePath = options.Value.DatabasePath;
        if (string.IsNullOrWhiteSpace(databasePath))
            databasePath = Path.Combine(AppContext.BaseDirectory, "Data", "facerec.db");
        else if (!Path.IsPathRooted(databasePath))
            databasePath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, databasePath));

        string dataDirectory = Path.GetDirectoryName(databasePath) ?? AppContext.BaseDirectory;
        _rootDirectory = Path.Combine(dataDirectory, "anpr-benchmarks");
        _ledgerPath = Path.Combine(_rootDirectory, "range-session-ledger.jsonl");
        _exportDirectory = Path.Combine(_rootDirectory, "exports");
    }

    public Task<AnprRangeBenchmarkSession> StartSessionAsync(AnprRangeSessionInput input)
    {
        AnprRangeBenchmarkRules.Validate(input);
        AnprRangeBenchmarkSession[] sessions = LoadLatestSessions();
        if (sessions.Any(session => session.Status == AnprRangeBenchmarkRules.Active
                                    && string.Equals(session.Camera, input.Camera, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("This camera already has an active range benchmark session.");
        }

        DateTime now = DateTime.UtcNow;
        var session = new AnprRangeBenchmarkSession
        {
            SessionId = Guid.NewGuid(),
            RevisionId = Guid.NewGuid(),
            RevisionUtc = now,
            Status = AnprRangeBenchmarkRules.Active,
            StartedUtc = now,
            Camera = input.Camera.Trim(),
            PlateType = input.PlateType,
            GroundTruth = AnprRangeBenchmarkRules.NormalizePlate(input.GroundTruth),
            DistanceMeters = Math.Round(input.DistanceMeters, 1),
            ExpectedPasses = input.ExpectedPasses,
            Lighting = input.Lighting,
            Weather = input.Weather,
            Operator = string.IsNullOrWhiteSpace(input.Operator) ? "unknown" : input.Operator.Trim(),
            Notes = (input.Notes ?? string.Empty).Trim()
        };

        AppendRevision(session);
        _logger.LogInformation(
            "ANPR range benchmark {SessionId} started for {Camera} at {Distance:F1} m.",
            session.SessionId,
            session.Camera,
            session.DistanceMeters);
        return Task.FromResult(session);
    }

    public async Task<AnprRangeBenchmarkSession> CompleteSessionAsync(Guid sessionId, string operatorName)
    {
        AnprRangeBenchmarkSession session = LoadLatestSessions()
            .FirstOrDefault(item => item.SessionId == sessionId)
            ?? throw new InvalidOperationException("The benchmark session could not be found.");

        if (session.Status != AnprRangeBenchmarkRules.Active)
            throw new InvalidOperationException("Only an active benchmark session can be completed.");

        DateTime completedUtc = DateTime.UtcNow;
        IReadOnlyList<AnprDatasetSample> allSamples = await _dataset.LoadSamplesAsync(10000);
        AnprDatasetSample[] samples = allSamples
            .Where(sample => sample.TimestampUtc >= session.StartedUtc && sample.TimestampUtc <= completedUtc)
            .Where(sample => CameraMatches(sample.Camera, session.Camera))
            .ToArray();

        string terminalOutcome = await FindTerminalOutcomeAsync(
            session.Camera,
            session.GroundTruth,
            session.StartedUtc,
            completedUtc);

        AnprRangeSessionMetrics metrics = AnprRangeBenchmarkRules.CalculateMetrics(
            samples,
            session.GroundTruth,
            session.ExpectedPasses,
            terminalOutcome,
            session.StartedUtc,
            completedUtc);

        var completed = new AnprRangeBenchmarkSession
        {
            SessionId = session.SessionId,
            RevisionId = Guid.NewGuid(),
            RevisionUtc = completedUtc,
            Status = AnprRangeBenchmarkRules.Completed,
            StartedUtc = session.StartedUtc,
            CompletedUtc = completedUtc,
            Camera = session.Camera,
            PlateType = session.PlateType,
            GroundTruth = session.GroundTruth,
            DistanceMeters = session.DistanceMeters,
            ExpectedPasses = session.ExpectedPasses,
            Lighting = session.Lighting,
            Weather = session.Weather,
            Operator = string.IsNullOrWhiteSpace(operatorName) ? session.Operator : operatorName.Trim(),
            Notes = session.Notes,
            Metrics = metrics
        };

        AppendRevision(completed);
        _logger.LogInformation(
            "ANPR range benchmark {SessionId} completed: exact={Exact}/{Expected}, status={Readiness}.",
            completed.SessionId,
            metrics.ExactReadPasses,
            metrics.ExpectedPasses,
            metrics.ReadinessStatus);
        return completed;
    }

    public Task<AnprReadinessDashboard> LoadDashboardAsync()
    {
        AnprRangeBenchmarkSession[] sessions = LoadLatestSessions()
            .OrderByDescending(session => session.StartedUtc)
            .ToArray();
        AnprDistanceBenchmark[] distances = AnprRangeBenchmarkRules.StandardDistances
            .Select(distance => AnprRangeBenchmarkRules.SummarizeDistance(distance, sessions))
            .ToArray();

        AnprRangeBenchmarkSession[] completed = sessions
            .Where(session => session.Status == AnprRangeBenchmarkRules.Completed && session.Metrics != null)
            .ToArray();
        int expected = completed.Sum(session => session.Metrics!.ExpectedPasses);
        int exact = completed.Sum(session => session.Metrics!.ExactReadPasses);
        int reviewed = completed.Sum(session => session.Metrics!.ReviewedGroups);
        int falseCrops = completed.Sum(session => session.Metrics!.FalseCropGroups);
        double exactRate = expected == 0 ? 0 : (double)exact / expected;
        double? falseRate = reviewed == 0 ? null : (double)falseCrops / reviewed;
        double? recommended = distances
            .Where(distance => distance.Status == "Operational")
            .Select(distance => (double?)distance.DistanceMeters)
            .Max();

        string overallStatus;
        string overallMessage;
        if (completed.Length == 0)
        {
            overallStatus = "Evidence Pending";
            overallMessage = "Create controlled 3 m, 5 m, 7 m and 10 m sessions when a verified real plate is available.";
        }
        else if (recommended.HasValue)
        {
            overallStatus = "Provisional Range";
            overallMessage = $"The highest currently operational measured band is {recommended.Value:0.#} m. Repeat under day and night conditions before deployment sign-off.";
        }
        else
        {
            overallStatus = "Calibration Required";
            overallMessage = "Completed evidence has not yet established an operational distance band.";
        }

        return Task.FromResult(new AnprReadinessDashboard(
            sessions,
            distances,
            LoadReplayEvidence(),
            completed.Length,
            sessions.Count(session => session.Status == AnprRangeBenchmarkRules.Active),
            expected,
            exact,
            exactRate,
            falseRate,
            recommended,
            overallStatus,
            overallMessage,
            DateTime.UtcNow));
    }

    public async Task<AnprRangeExportResult> CreateExportAsync()
    {
        AnprReadinessDashboard dashboard = await LoadDashboardAsync();
        Directory.CreateDirectory(_exportDirectory);
        string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        string baseName = $"campusguard-anpr-readiness-{stamp}";
        string zipName = baseName + ".zip";
        string zipPath = Path.Combine(_exportDirectory, zipName);
        string json = JsonSerializer.Serialize(dashboard, new JsonSerializerOptions(JsonOptions)
        {
            WriteIndented = true
        });
        string csv = BuildCsv(dashboard);

        await using (var stream = new FileStream(zipPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            WriteArchiveText(archive, "readiness.json", json);
            WriteArchiveText(archive, "distance-summary.csv", csv);
        }

        return new AnprRangeExportResult(
            zipName,
            dashboard.CompletedSessions,
            dashboard.Distances.Count(distance => distance.CompletedSessions > 0),
            DateTime.UtcNow);
    }

    public string? ResolveExportPath(string name)
    {
        if (!AnprRangeBenchmarkRules.IsSafeExportFileName(name))
            return null;

        string path = Path.Combine(_exportDirectory, name);
        return File.Exists(path) ? path : null;
    }

    private AnprRangeBenchmarkSession[] LoadLatestSessions()
    {
        if (!File.Exists(_ledgerPath))
            return Array.Empty<AnprRangeBenchmarkSession>();

        var latest = new Dictionary<Guid, AnprRangeBenchmarkSession>();
        foreach (string line in ReadLinesShared(_ledgerPath))
        {
            try
            {
                AnprRangeBenchmarkSession? session = JsonSerializer.Deserialize<AnprRangeBenchmarkSession>(line, JsonOptions);
                if (session == null || session.SessionId == Guid.Empty)
                    continue;

                if (!latest.TryGetValue(session.SessionId, out AnprRangeBenchmarkSession? current)
                    || session.RevisionUtc >= current.RevisionUtc)
                {
                    latest[session.SessionId] = session;
                }
            }
            catch (JsonException)
            {
                // Append-only ledgers tolerate one incomplete line after a process interruption.
            }
        }

        return latest.Values.ToArray();
    }

    private void AppendRevision(AnprRangeBenchmarkSession session)
    {
        lock (_writeGate)
        {
            Directory.CreateDirectory(_rootDirectory);
            string json = JsonSerializer.Serialize(session, JsonOptions);
            File.AppendAllText(_ledgerPath, json + Environment.NewLine, new UTF8Encoding(false));
        }
    }

    private static bool CameraMatches(string observed, string configured)
    {
        if (string.Equals(observed, configured, StringComparison.OrdinalIgnoreCase))
            return true;

        return string.Equals(CameraKey(observed), CameraKey(configured), StringComparison.OrdinalIgnoreCase);
    }

    private static string CameraKey(string value)
    {
        int marker = value.IndexOf(" [", StringComparison.Ordinal);
        return (marker > 0 ? value[..marker] : value).Trim();
    }

    private async Task<string> FindTerminalOutcomeAsync(
        string camera,
        string groundTruth,
        DateTime startedUtc,
        DateTime completedUtc)
    {
        string normalizedTruth = AnprRangeBenchmarkRules.NormalizePlate(groundTruth);
        string cameraKey = CameraKey(camera);
        string outcome = "Not observed";
        var result = await _systemLogs.ReadRecentAsync(startedUtc.AddMinutes(-1));

        foreach (var entry in result.Entries
                     .Where(entry => entry.TimestampUtc >= startedUtc.AddSeconds(-2)
                                     && entry.TimestampUtc <= completedUtc.AddSeconds(2))
                     .OrderBy(entry => entry.TimestampUtc)
                     .ThenBy(entry => entry.LineNumber))
        {
            string text = entry.Message + " " + entry.Details;
            if (!text.Contains("ANPR", StringComparison.OrdinalIgnoreCase)
                || !text.Contains(cameraKey, StringComparison.OrdinalIgnoreCase)
                || !text.Contains(normalizedTruth, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (text.Contains("PLATE:", StringComparison.OrdinalIgnoreCase))
            {
                outcome = "Plate event emitted";
            }
            else if (text.Contains("CONSENSUS", StringComparison.OrdinalIgnoreCase)
                     && text.Contains("accepted", StringComparison.OrdinalIgnoreCase)
                     && outcome != "Plate event emitted")
            {
                outcome = "Consensus accepted";
            }
            else if (text.Contains("PROMOTION EXPIRED", StringComparison.OrdinalIgnoreCase)
                     && outcome is not "Plate event emitted" and not "Consensus accepted")
            {
                outcome = "Promotion expired";
            }
            else if (text.Contains("PP-OCR PROMOTED", StringComparison.OrdinalIgnoreCase)
                     && outcome is "Not observed" or "Promotion hook active")
            {
                outcome = "PP-OCR promoted";
            }
            else if (text.Contains("PROMOTION HOOK ACTIVE", StringComparison.OrdinalIgnoreCase)
                     && outcome == "Not observed")
            {
                outcome = "Promotion hook active";
            }
        }

        return outcome;
    }

    private AnprReplayEvidence LoadReplayEvidence()
    {
        string? directory = FindReplayDirectory();
        if (directory == null)
            return MissingReplay();

        string? path = Directory.EnumerateFiles(directory, "u20-8-recorded-replay-*.json")
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
        if (path == null)
            return MissingReplay();

        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement root = document.RootElement;
            JsonElement assertions = root.GetProperty("Assertions");
            JsonElement summary = root.GetProperty("TestSummary");
            DateTime? generated = root.TryGetProperty("GeneratedUtc", out JsonElement generatedElement)
                && DateTime.TryParse(generatedElement.GetString(), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime parsed)
                ? parsed
                : null;

            return new AnprReplayEvidence(
                true,
                generated,
                root.TryGetProperty("Source", out JsonElement source) ? source.GetString() ?? "U20.8 recorded replay" : "U20.8 recorded replay",
                summary.TryGetProperty("Passed", out JsonElement passed) ? passed.GetInt32() : 0,
                summary.TryGetProperty("Total", out JsonElement total) ? total.GetInt32() : 0,
                assertions.TryGetProperty("RelatedCrnnJitterRetainsCzp275", out JsonElement retained) && retained.GetBoolean(),
                assertions.TryGetProperty("ExactTerminalConsensusCompletes", out JsonElement terminal) && terminal.GetBoolean(),
                assertions.TryGetProperty("CompactNp993TrackRemainsIndependent", out JsonElement independent) && independent.GetBoolean(),
                assertions.TryGetProperty("UnrelatedNextVehicleClearsOldCandidate", out JsonElement reset) && reset.GetBoolean(),
                Path.GetFileName(path),
                root.TryGetProperty("Limitation", out JsonElement limitation)
                    ? limitation.GetString() ?? "Software replay only."
                    : "Software replay only; live optical range remains pending.");
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException
                                   or KeyNotFoundException or FormatException)
        {
            _logger.LogWarning(ex, "Could not read U20.8 recorded replay evidence from {Path}.", path);
            return MissingReplay();
        }
    }

    private static AnprReplayEvidence MissingReplay() => new(
        false, null, "U20.8 replay report not found", 0, 0,
        false, false, false, false, string.Empty,
        "Apply U20.8 or restore its replay report before using offline evidence.");

    private static string? FindReplayDirectory()
    {
        var candidates = new List<string>
        {
            Path.Combine(Directory.GetCurrentDirectory(), "_anpr_replay_reports")
        };

        DirectoryInfo? current = new(AppContext.BaseDirectory);
        for (int depth = 0; depth < 8 && current != null; depth++, current = current.Parent)
            candidates.Add(Path.Combine(current.FullName, "_anpr_replay_reports"));

        return candidates
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(Directory.Exists);
    }

    private static void WriteArchiveText(ZipArchive archive, string name, string content)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using Stream stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(content);
    }

    private static string BuildCsv(AnprReadinessDashboard dashboard)
    {
        var csv = new StringBuilder();
        csv.AppendLine("distance_m,sessions,expected_passes,candidate_groups,exact_reads,wrong_reads,no_reads,detection_rate,exact_read_rate,wrong_read_rate,median_crop_width,median_crop_height,average_confidence,false_crop_rate,status,last_completed_utc");
        foreach (AnprDistanceBenchmark distance in dashboard.Distances)
        {
            csv.Append(distance.DistanceMeters.ToString("0.0", CultureInfo.InvariantCulture)).Append(',')
                .Append(distance.CompletedSessions).Append(',')
                .Append(distance.ExpectedPasses).Append(',')
                .Append(distance.CandidateGroups).Append(',')
                .Append(distance.ExactReadPasses).Append(',')
                .Append(distance.WrongReadPasses).Append(',')
                .Append(distance.NoReadPasses).Append(',')
                .Append(distance.DetectionRate.ToString("0.000", CultureInfo.InvariantCulture)).Append(',')
                .Append(distance.ExactReadRate.ToString("0.000", CultureInfo.InvariantCulture)).Append(',')
                .Append(distance.WrongReadRate.ToString("0.000", CultureInfo.InvariantCulture)).Append(',')
                .Append(distance.MedianCropWidth).Append(',')
                .Append(distance.MedianCropHeight).Append(',')
                .Append(distance.AverageConfidence.ToString("0.000", CultureInfo.InvariantCulture)).Append(',')
                .Append(distance.FalseCropRate?.ToString("0.000", CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
                .Append(Csv(distance.Status)).Append(',')
                .Append(distance.LastCompletedUtc?.ToString("o", CultureInfo.InvariantCulture) ?? string.Empty)
                .AppendLine();
        }

        return csv.ToString();
    }

    private static string Csv(string value) =>
        "\"" + (value ?? string.Empty).Replace("\"", "\"\"") + "\"";

    private static IEnumerable<string> ReadLinesShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        while (reader.ReadLine() is { } line)
            yield return line;
    }


}
