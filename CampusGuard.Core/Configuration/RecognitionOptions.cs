namespace CampusGuard.Core.Configuration;

/// <summary>
/// Recognition options consumed by Core/Infrastructure services (the
/// gallery). Bound from the same "RecognitionSettings" configuration
/// section the VisionWorker uses, so both layers stay in sync without a
/// project-reference from Infrastructure to the worker.
/// </summary>
public class RecognitionOptions
{
    public const string SectionName = "RecognitionSettings";

    /// <summary>
    /// Enrollment folder: one sub-folder per person. Folder-name
    /// suffixes assign watchlist categories:
    ///   "Dr Naqeeb [VIP]", "Suspect X [BLACKLIST]".
    /// Relative paths resolve against the exe folder.
    /// </summary>
    public string EnrollPath { get; set; } = "Enroll";

    /// <summary>
    /// Cosine similarity threshold for a positive match. Calibrated
    /// live: genuine same-camera scores ~0.7+, hardest lookalikes peak
    /// near 0.35, so 0.50 is the default.
    /// </summary>
    public double MatchThreshold { get; set; } = 0.50;
}
