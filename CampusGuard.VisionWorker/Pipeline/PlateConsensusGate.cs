using System.Collections.Concurrent;

namespace CampusGuard.VisionWorker.Pipeline;

/// <summary>
/// U19: temporal confirmation for noisy ANPR reads. Candidates are kept per
/// camera for a short rolling window. A plate is accepted only when one text
/// has enough exact/similar support; near-duplicates of the last accepted
/// plate remain suppressed during the stationary-vehicle cooldown.
/// </summary>
public sealed class PlateConsensusGate
{
    private readonly ConcurrentDictionary<string, CameraState> _states =
        new(StringComparer.OrdinalIgnoreCase);

    // Called only after the spatial scope has retired, under camera admission.
    public void Reset(string scope) => _states.TryRemove(scope, out _);

    public bool CanReachMinimumSamples(string scope, DateTime nowUtc, int minimumSamples, double windowSeconds)
    {
        if (!_states.TryGetValue(scope, out var state)) return false;
        lock (state.Sync)
            return state.Samples.Count(s => (nowUtc - s.TimestampUtc).TotalSeconds <= Math.Max(.5, windowSeconds))
                >= Math.Max(2, minimumSamples) - 1;
    }

    // Conservative preparation hint for frames whose diagnostic and operational
    // crops can associate with different tracks. Actual selection remains unchanged.
    public bool AnyScopeCanReachMinimumSamples(DateTime nowUtc, int minimumSamples, double windowSeconds) =>
        _states.Keys.Any(scope => CanReachMinimumSamples(scope, nowUtc, minimumSamples, windowSeconds));

    public PlateConsensusDecision Observe(
        string cameraName,
        string rawText,
        double readConfidence,
        float detectorScore,
        DateTime nowUtc,
        int minimumSamples,
        int minimumSupport,
        double minimumSupportRatio,
        double windowSeconds,
        int maximumEditDistance,
        double duplicateCooldownSeconds)
    {
        string text = Normalize(rawText);
        if (text.Length == 0)
            return PlateConsensusDecision.Rejected("empty-normalized-read");

        minimumSamples = Math.Max(2, minimumSamples);
        minimumSupport = Math.Max(2, Math.Min(minimumSupport, minimumSamples));
        minimumSupportRatio = Math.Clamp(minimumSupportRatio, 0.50, 1.0);
        windowSeconds = Math.Max(0.5, windowSeconds);
        maximumEditDistance = Math.Clamp(maximumEditDistance, 0, 2);
        duplicateCooldownSeconds = Math.Max(0, duplicateCooldownSeconds);

        var state = _states.GetOrAdd(cameraName, static _ => new CameraState());

        lock (state.Sync)
        {
            if (state.LastAcceptedText is { Length: > 0 } last &&
                duplicateCooldownSeconds > 0 &&
                (nowUtc - state.LastAcceptedUtc).TotalSeconds < duplicateCooldownSeconds &&
                EditDistance(last, text) <= maximumEditDistance)
            {
                state.Samples.Clear();
                return PlateConsensusDecision.Suppressed(last, "duplicate-cooldown");
            }

            state.Samples.RemoveAll(s =>
                (nowUtc - s.TimestampUtc).TotalSeconds > windowSeconds);

            state.Samples.Add(new Sample(
                text,
                Math.Clamp(readConfidence, 0, 1),
                Math.Clamp(detectorScore, 0, 1),
                nowUtc));

            if (state.Samples.Count < minimumSamples)
                return PlateConsensusDecision.Waiting(state.Samples.Count, minimumSamples);

            CandidateScore? winner = null;
            foreach (string candidate in state.Samples.Select(s => s.Text).Distinct(StringComparer.Ordinal))
            {
                var supporters = state.Samples
                    .Where(s => EditDistance(candidate, s.Text) <= maximumEditDistance)
                    .ToArray();

                int exact = supporters.Count(s => string.Equals(s.Text, candidate, StringComparison.Ordinal));
                double weighted = supporters.Sum(s => 0.55 + (0.30 * s.ReadConfidence) + (0.15 * s.DetectorScore));
                var score = new CandidateScore(candidate, supporters.Length, exact, weighted);

                if (winner == null || IsBetter(score, winner))
                    winner = score;
            }

            if (winner == null)
                return PlateConsensusDecision.Waiting(state.Samples.Count, minimumSamples);

            double ratio = winner.Support / (double)state.Samples.Count;
            bool enoughSupport = winner.Support >= minimumSupport && ratio >= minimumSupportRatio;
            bool hasReliableAnchor = winner.ExactCount >= 2;

            if (!enoughSupport || !hasReliableAnchor)
            {
                // Bound memory even when a scene remains noisy forever.
                int maxSamples = Math.Max(minimumSamples * 2, 12);
                if (state.Samples.Count > maxSamples)
                    state.Samples.RemoveRange(0, state.Samples.Count - maxSamples);

                return PlateConsensusDecision.Unstable(
                    winner.Text, winner.Support, state.Samples.Count, ratio);
            }

            var bestSample = state.Samples
                .Where(s => EditDistance(winner.Text, s.Text) <= maximumEditDistance)
                .OrderByDescending(s => string.Equals(s.Text, winner.Text, StringComparison.Ordinal))
                .ThenByDescending(s => s.ReadConfidence)
                .ThenByDescending(s => s.DetectorScore)
                .First();

            state.LastAcceptedText = winner.Text;
            state.LastAcceptedUtc = nowUtc;
            state.Samples.Clear();

            return PlateConsensusDecision.Accepted(
                winner.Text,
                winner.Support,
                ratio,
                bestSample.ReadConfidence,
                bestSample.DetectorScore);
        }
    }

    public static string Normalize(string? value) =>
        new((value ?? string.Empty)
            .Where(char.IsLetterOrDigit)
            .Select(char.ToUpperInvariant)
            .ToArray());

    internal static int EditDistance(string left, string right)
    {
        if (left.Length == 0) return right.Length;
        if (right.Length == 0) return left.Length;

        var previous = new int[right.Length + 1];
        var current = new int[right.Length + 1];
        for (int j = 0; j <= right.Length; j++) previous[j] = j;

        for (int i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= right.Length; j++)
            {
                int cost = left[i - 1] == right[j - 1] ? 0 : 1;
                current[j] = Math.Min(
                    Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + cost);
            }
            (previous, current) = (current, previous);
        }

        return previous[right.Length];
    }

    private static bool IsBetter(CandidateScore candidate, CandidateScore current)
    {
        if (candidate.ExactCount != current.ExactCount)
            return candidate.ExactCount > current.ExactCount;
        if (candidate.Support != current.Support)
            return candidate.Support > current.Support;
        if (Math.Abs(candidate.WeightedSupport - current.WeightedSupport) > 0.0001)
            return candidate.WeightedSupport > current.WeightedSupport;
        return string.CompareOrdinal(candidate.Text, current.Text) < 0;
    }

    private sealed class CameraState
    {
        public object Sync { get; } = new();
        public List<Sample> Samples { get; } = new();
        public string? LastAcceptedText { get; set; }
        public DateTime LastAcceptedUtc { get; set; }
    }

    private sealed record Sample(string Text, double ReadConfidence, float DetectorScore, DateTime TimestampUtc);
    private sealed record CandidateScore(string Text, int Support, int ExactCount, double WeightedSupport);
}

public sealed record PlateConsensusDecision(
    PlateConsensusStatus Status,
    string? PlateText,
    int Support,
    int SampleCount,
    double SupportRatio,
    double ReadConfidence,
    float DetectorScore,
    string Reason)
{
    public static PlateConsensusDecision Waiting(int count, int required) =>
        new(PlateConsensusStatus.Waiting, null, 0, count, 0, 0, 0, $"waiting-{count}-of-{required}");

    public static PlateConsensusDecision Unstable(string text, int support, int total, double ratio) =>
        new(PlateConsensusStatus.Unstable, text, support, total, ratio, 0, 0, "insufficient-consensus");

    public static PlateConsensusDecision Accepted(string text, int support, double ratio, double confidence, float score) =>
        new(PlateConsensusStatus.Accepted, text, support, support, ratio, confidence, score, "consensus-verified");

    public static PlateConsensusDecision Suppressed(string text, string reason) =>
        new(PlateConsensusStatus.SuppressedDuplicate, text, 0, 0, 0, 0, 0, reason);

    public static PlateConsensusDecision Rejected(string reason) =>
        new(PlateConsensusStatus.Rejected, null, 0, 0, 0, 0, 0, reason);
}

public enum PlateConsensusStatus
{
    Waiting,
    Unstable,
    Accepted,
    SuppressedDuplicate,
    Rejected
}
