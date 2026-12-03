using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using CampusGuard.Infrastructure.AI.Anpr;

namespace CampusGuard.VisionWorker.Pipeline;

/// <summary>
/// U20.7.1.1: collects strict PP-OCRv6 evidence, retains a spatial-track
/// candidate across long-range CRNN jitter and short detector gaps while
/// temporal/glyph consensus runs, and still guarantees a bounded terminal
/// outcome. A candidate may become operational only after CompleteConsensus
/// confirms it. Conflicting strong shadow evidence continues to fail closed.
/// </summary>
public sealed class PlatePaddlePromotionGate
{
    private readonly ConcurrentDictionary<string, CameraState> _states =
        new(StringComparer.OrdinalIgnoreCase);

    // Called only after the spatial scope has retired, under camera admission.
    public void Reset(string scope) => _states.TryRemove(scope, out _);

    // Preparation must not consume evaluation cadence or confirmation.
    public bool CanBeginEvaluation(string scope, DateTime nowUtc, double minimumIntervalSeconds)
    {
        if (!_states.TryGetValue(scope, out var state)) return true;
        lock (state.Sync)
            return !state.IsTerminal && string.IsNullOrWhiteSpace(state.PromotedPlate) &&
                (state.LastEvaluationUtc == default ||
                 (nowUtc - state.LastEvaluationUtc).TotalSeconds >= Math.Max(.25, minimumIntervalSeconds));
    }

    public bool TryBeginEvaluation(
        string cameraName,
        DateTime nowUtc,
        double minimumIntervalSeconds)
    {
        minimumIntervalSeconds = Math.Max(0.25, minimumIntervalSeconds);
        CameraState state = _states.GetOrAdd(
            cameraName,
            static _ => new CameraState());

        lock (state.Sync)
        {
            state.MissingSinceUtc = null;
            if (state.IsTerminal ||
                !string.IsNullOrWhiteSpace(state.PromotedPlate))
            {
                return false;
            }

            if (state.LastEvaluationUtc != default &&
                (nowUtc - state.LastEvaluationUtc).TotalSeconds <
                    minimumIntervalSeconds)
            {
                return false;
            }

            state.LastEvaluationUtc = nowUtc;
            return true;
        }
    }

    public PlatePaddlePromotionDecision Observe(
        string cameraName,
        string? primaryPlate,
        PlateShadowRead shadow,
        DateTime nowUtc,
        int minimumVariantVotes,
        double minimumConfidence,
        int minimumFrameConfirmations,
        double observationWindowSeconds,
        int minimumPlateLength,
        int maximumPlateLength)
    {
        CameraState state = _states.GetOrAdd(
            cameraName,
            static _ => new CameraState());

        lock (state.Sync)
        {
            state.MissingSinceUtc = null;
            ResetLockedPromotionForUnrelatedPrimary(
                state,
                primaryPlate,
                minimumPlateLength,
                maximumPlateLength);
            Prune(state, nowUtc, observationWindowSeconds);

            bool primaryValid = PlateOperationalFormatValidator.IsPlausible(
                primaryPlate,
                minimumPlateLength,
                maximumPlateLength);

            if (state.IsTerminal)
                return BuildTerminalDecision(state, primaryValid);

            PlatePaddleEvidenceAssessment assessment = AssessEvidence(
                shadow,
                minimumVariantVotes,
                minimumConfidence,
                minimumPlateLength,
                maximumPlateLength);

            if (!string.IsNullOrWhiteSpace(state.PromotedPlate))
            {
                if (assessment.IsStrong)
                {
                    if (!PlateCanonicalTrackGate.AreEquivalent(
                            state.PromotedPlate,
                            assessment.NormalizedPlate))
                    {
                        return SetTerminal(
                            state,
                            PlatePaddlePromotionStatus.Conflict,
                            null,
                            $"post-promotion-strong-conflict:{state.PromotedPlate}!={assessment.NormalizedPlate}",
                            primaryValid,
                            nowUtc);
                    }

                    AddObservation(state, assessment, shadow, nowUtc);
                }

                return BuildCandidateOrTimeoutDecision(
                    state,
                    nowUtc,
                    observationWindowSeconds,
                    primaryValid);
            }

            if (assessment.IsStrong)
                AddObservation(state, assessment, shadow, nowUtc);

            return Decide(
                state,
                primaryPlate,
                nowUtc,
                minimumFrameConfirmations,
                observationWindowSeconds,
                minimumPlateLength,
                maximumPlateLength);
        }
    }

    public PlatePaddlePromotionDecision GetDecision(
        string cameraName,
        string? primaryPlate,
        DateTime nowUtc,
        int minimumFrameConfirmations,
        double observationWindowSeconds,
        int minimumPlateLength,
        int maximumPlateLength)
    {
        if (!_states.TryGetValue(cameraName, out CameraState? state))
        {
            return PlatePaddlePromotionDecision.None(
                PlateOperationalFormatValidator.IsPlausible(
                    primaryPlate,
                    minimumPlateLength,
                    maximumPlateLength));
        }

        lock (state.Sync)
        {
            ResetLockedPromotionForUnrelatedPrimary(
                state,
                primaryPlate,
                minimumPlateLength,
                maximumPlateLength);
            Prune(state, nowUtc, observationWindowSeconds);
            return Decide(
                state,
                primaryPlate,
                nowUtc,
                minimumFrameConfirmations,
                observationWindowSeconds,
                minimumPlateLength,
                maximumPlateLength);
        }
    }

    public PlatePaddlePromotionDecision CompleteConsensus(
        string cameraName,
        string resolvedPlate,
        DateTime nowUtc,
        int minimumPlateLength,
        int maximumPlateLength,
        string reason)
    {
        string normalized = PlateOperationalFormatValidator.Normalize(
            resolvedPlate);
        bool resolvedValid = PlateOperationalFormatValidator.IsPlausible(
            normalized,
            minimumPlateLength,
            maximumPlateLength);

        if (!_states.TryGetValue(cameraName, out CameraState? state))
        {
            return PlatePaddlePromotionDecision.None(resolvedValid);
        }

        lock (state.Sync)
        {
            state.MissingSinceUtc = null;
            if (state.IsTerminal)
                return BuildTerminalDecision(state, resolvedValid);

            if (string.IsNullOrWhiteSpace(state.PromotedPlate))
            {
                return SetTerminal(
                    state,
                    PlatePaddlePromotionStatus.Expired,
                    null,
                    "consensus-completed-without-active-candidate",
                    resolvedValid,
                    nowUtc);
            }

            if (!resolvedValid)
            {
                return SetTerminal(
                    state,
                    PlatePaddlePromotionStatus.ReviewRequired,
                    null,
                    $"consensus-result-invalid:{normalized}",
                    resolvedValid,
                    nowUtc);
            }

            string activeCandidate =
                PlateOperationalFormatValidator.Normalize(state.PromotedPlate);
            bool exactCandidate = string.Equals(
                activeCandidate,
                normalized,
                StringComparison.Ordinal);
            if (!exactCandidate &&
                !PlatePaddleAmbiguityGuard.AreOQEquivalent(
                    activeCandidate,
                    normalized))
            {
                return SetTerminal(
                    state,
                    PlatePaddlePromotionStatus.ReviewRequired,
                    null,
                    $"consensus-result-conflicts:{state.PromotedPlate}!={normalized}",
                    resolvedValid,
                    nowUtc);
            }

            return SetTerminal(
                state,
                PlatePaddlePromotionStatus.Promoted,
                normalized,
                $"consensus-completed:{reason}",
                resolvedValid,
                nowUtc);
        }
    }

    public PlatePaddlePromotionDecision RequireReview(
        string cameraName,
        DateTime nowUtc,
        string reason)
    {
        CameraState state = _states.GetOrAdd(
            cameraName,
            static _ => new CameraState());

        lock (state.Sync)
        {
            state.MissingSinceUtc = null;
            if (state.IsTerminal)
                return BuildTerminalDecision(state, primaryValid: false);

            return SetTerminal(
                state,
                PlatePaddlePromotionStatus.ReviewRequired,
                null,
                reason,
                primaryValid: false,
                nowUtc);
        }
    }

    public void ObservePresence(string cameraName)
    {
        if (!_states.TryGetValue(cameraName, out CameraState? state))
            return;

        lock (state.Sync)
            state.MissingSinceUtc = null;
    }

    public bool ObserveNoPlate(
        string cameraName,
        DateTime nowUtc,
        double leaveSeconds)
    {
        if (!_states.TryGetValue(cameraName, out CameraState? state))
            return false;

        leaveSeconds = Math.Max(1.0, leaveSeconds);
        lock (state.Sync)
        {
            state.MissingSinceUtc ??= nowUtc;
            if ((nowUtc - state.MissingSinceUtc.Value).TotalSeconds < leaveSeconds)
                return false;

            _states.TryRemove(cameraName, out _);
            return true;
        }
    }

    public static bool IsStrongExactEvidence(
        PlateShadowRead shadow,
        int minimumVariantVotes,
        double minimumConfidence,
        int minimumPlateLength,
        int maximumPlateLength,
        out string normalizedPlate)
    {
        PlatePaddleEvidenceAssessment assessment = AssessEvidence(
            shadow,
            minimumVariantVotes,
            minimumConfidence,
            minimumPlateLength,
            maximumPlateLength);
        normalizedPlate = assessment.NormalizedPlate;
        return assessment.IsStrong;
    }

    public static PlatePaddleEvidenceAssessment AssessEvidence(
        PlateShadowRead shadow,
        int minimumVariantVotes,
        double minimumConfidence,
        int minimumPlateLength,
        int maximumPlateLength)
    {
        string normalizedPlate =
            PlateOperationalFormatValidator.Normalize(shadow.Text);
        minimumVariantVotes = Math.Max(2, minimumVariantVotes);
        minimumConfidence = Math.Clamp(minimumConfidence, 0, 1);

        if (!shadow.IsAvailable)
        {
            return PlatePaddleEvidenceAssessment.Rejected(
                normalizedPlate,
                "shadow-unavailable");
        }

        if (shadow.Ensemble == null)
        {
            return PlatePaddleEvidenceAssessment.Rejected(
                normalizedPlate,
                "ensemble-evidence-missing");
        }

        if (!shadow.Ensemble.IsExact)
        {
            return PlatePaddleEvidenceAssessment.Rejected(
                normalizedPlate,
                $"ensemble-not-exact:{shadow.Ensemble.Mode}");
        }

        if (shadow.Ensemble.Votes < minimumVariantVotes)
        {
            return PlatePaddleEvidenceAssessment.Rejected(
                normalizedPlate,
                $"variant-votes-below-threshold:{shadow.Ensemble.Votes}/{minimumVariantVotes}",
                shadow.Ensemble.Votes,
                shadow.Confidence);
        }

        if (shadow.Confidence < minimumConfidence)
        {
            return PlatePaddleEvidenceAssessment.Rejected(
                normalizedPlate,
                $"confidence-below-threshold:{shadow.Confidence:F2}/{minimumConfidence:F2}",
                shadow.Ensemble.Votes,
                shadow.Confidence);
        }

        if (!PlateOperationalFormatValidator.IsPlausible(
                normalizedPlate,
                minimumPlateLength,
                maximumPlateLength))
        {
            return PlatePaddleEvidenceAssessment.Rejected(
                normalizedPlate,
                $"operational-format-invalid:{normalizedPlate}",
                shadow.Ensemble.Votes,
                shadow.Confidence);
        }

        return PlatePaddleEvidenceAssessment.Strong(
            normalizedPlate,
            shadow.Ensemble.Votes,
            shadow.Confidence);
    }

    private static PlatePaddlePromotionDecision Decide(
        CameraState state,
        string? primaryPlate,
        DateTime nowUtc,
        int minimumFrameConfirmations,
        double observationWindowSeconds,
        int minimumPlateLength,
        int maximumPlateLength)
    {
        minimumFrameConfirmations = Math.Max(2, minimumFrameConfirmations);
        bool primaryValid = PlateOperationalFormatValidator.IsPlausible(
            primaryPlate,
            minimumPlateLength,
            maximumPlateLength);

        if (state.IsTerminal)
            return BuildTerminalDecision(state, primaryValid);

        if (!string.IsNullOrWhiteSpace(state.PromotedPlate))
        {
            return BuildCandidateOrTimeoutDecision(
                state,
                nowUtc,
                observationWindowSeconds,
                primaryValid);
        }

        var groups = state.Observations
            .GroupBy(item => item.Plate, StringComparer.Ordinal)
            .Select(group => new
            {
                Plate = group.Key,
                Count = group.Count(),
                AverageConfidence = group.Average(item => item.Confidence),
                MaximumVariantVotes = group.Max(item => item.VariantVotes),
                FirstSeenUtc = group.Min(item => item.TimestampUtc),
                LastSeenUtc = group.Max(item => item.TimestampUtc)
            })
            .OrderByDescending(group => group.Count)
            .ThenByDescending(group => group.AverageConfidence)
            .ThenByDescending(group => group.LastSeenUtc)
            .ToArray();

        var winner = groups.FirstOrDefault(group =>
            group.Count >= minimumFrameConfirmations);
        if (winner != null)
        {
            state.PromotedPlate = winner.Plate;
            state.CandidateActivatedUtc ??= winner.FirstSeenUtc;
            return BuildDecision(
                state,
                PlatePaddlePromotionStatus.Promoted,
                winner.Plate,
                $"candidate-ready:{winner.Count}-frames/{winner.MaximumVariantVotes}-variants;awaiting-temporal-glyph-consensus",
                primaryValid,
                isTerminal: false);
        }

        if (groups.Length >= 2)
        {
            string conflict = string.Join(
                ",",
                groups.Select(group => $"{group.Plate}:{group.Count}"));
            return SetTerminal(
                state,
                PlatePaddlePromotionStatus.Conflict,
                null,
                $"strong-shadow-conflict:{conflict}",
                primaryValid,
                nowUtc);
        }

        if (groups.Length == 1)
        {
            return BuildDecision(
                state,
                PlatePaddlePromotionStatus.Pending,
                groups[0].Plate,
                $"waiting-for-second-strong-frame:{groups[0].Count}/{minimumFrameConfirmations}",
                primaryValid,
                isTerminal: false);
        }

        return PlatePaddlePromotionDecision.None(primaryValid);
    }

    private static PlatePaddlePromotionDecision BuildCandidateOrTimeoutDecision(
        CameraState state,
        DateTime nowUtc,
        double observationWindowSeconds,
        bool primaryValid)
    {
        observationWindowSeconds = Math.Max(1.0, observationWindowSeconds);

        // U20.7.1: long-range captures can deliver a correct strong read only
        // every few seconds because detector geometry, RTSP cadence and the
        // six-variant OCR ensemble are expensive. Keep the locked candidate
        // alive while fresh equivalent PP-OCR evidence continues, but retain
        // an absolute fail-closed deadline so a broken consensus path cannot
        // remain pending forever.
        double inactivityWindowSeconds = Math.Max(
            15.0,
            observationWindowSeconds * 2.5);
        double absoluteWindowSeconds = Math.Max(
            60.0,
            observationWindowSeconds * 10.0);
        DateTime activated = state.CandidateActivatedUtc ?? nowUtc;
        state.CandidateActivatedUtc ??= activated;
        DateTime lastStrongEvidence =
            state.LastStrongEvidenceUtc ?? activated;
        double lifetimeSeconds = (nowUtc - activated).TotalSeconds;
        double inactivitySeconds =
            (nowUtc - lastStrongEvidence).TotalSeconds;

        bool absoluteTimeout = lifetimeSeconds >= absoluteWindowSeconds;
        bool inactivityTimeout =
            inactivitySeconds >= inactivityWindowSeconds;
        if (absoluteTimeout || inactivityTimeout)
        {
            string candidate = state.PromotedPlate ?? "unresolved";
            string evidence = FormatOQEvidence(state);
            bool ambiguous = PlatePaddleAmbiguityGuard
                .HasPotentialOQAmbiguity(candidate) || state.HasOQConflict;
            string timeoutKind = absoluteTimeout
                ? $"absolute={lifetimeSeconds:F1}s/{absoluteWindowSeconds:F1}s"
                : $"idle={inactivitySeconds:F1}s/{inactivityWindowSeconds:F1}s";

            return SetTerminal(
                state,
                ambiguous
                    ? PlatePaddlePromotionStatus.ReviewRequired
                    : PlatePaddlePromotionStatus.Expired,
                null,
                ambiguous
                    ? $"consensus-timeout-with-oq-ambiguity:{candidate};{timeoutKind};{evidence}"
                    : $"consensus-timeout-without-terminal-resolution:{candidate};{timeoutKind}",
                primaryValid,
                nowUtc);
        }

        return BuildDecision(
            state,
            PlatePaddlePromotionStatus.Promoted,
            state.PromotedPlate,
            "candidate-awaiting-consensus",
            primaryValid,
            isTerminal: false);
    }

    private static void AddObservation(
        CameraState state,
        PlatePaddleEvidenceAssessment assessment,
        PlateShadowRead shadow,
        DateTime nowUtc)
    {
        state.Observations.Add(new Observation(
            assessment.NormalizedPlate,
            assessment.Confidence,
            assessment.VariantVotes,
            nowUtc));
        state.LastStrongEvidenceUtc = nowUtc;

        PlatePaddleVariantOQEvidence variantEvidence =
            PlatePaddleVariantOQEvidence.Parse(
                assessment.NormalizedPlate,
                shadow.Detail);

        foreach (KeyValuePair<int, PlatePaddleOQVote> item in
            variantEvidence.Votes)
        {
            int index = item.Key;
            PlatePaddleOQVote vote = item.Value;
            if (!state.OQVotes.TryGetValue(index, out MutableOQVote? existing))
            {
                existing = new MutableOQVote();
                state.OQVotes[index] = existing;
            }

            existing.OVotes += vote.OVotes;
            existing.QVotes += vote.QVotes;
        }
    }

    private static PlatePaddlePromotionDecision SetTerminal(
        CameraState state,
        PlatePaddlePromotionStatus status,
        string? plate,
        string reason,
        bool primaryValid,
        DateTime nowUtc)
    {
        state.TerminalStatus = status;
        state.TerminalPlate = plate;
        state.TerminalReason = reason;
        state.TerminalUtc = nowUtc;
        return BuildTerminalDecision(state, primaryValid);
    }

    private static PlatePaddlePromotionDecision BuildTerminalDecision(
        CameraState state,
        bool primaryValid)
    {
        return BuildDecision(
            state,
            state.TerminalStatus ?? PlatePaddlePromotionStatus.Expired,
            state.TerminalPlate,
            state.TerminalReason ?? "terminal-outcome-missing",
            primaryValid,
            isTerminal: true);
    }

    private static PlatePaddlePromotionDecision BuildDecision(
        CameraState state,
        PlatePaddlePromotionStatus status,
        string? plate,
        string reason,
        bool primaryValid = true,
        bool isTerminal = false)
    {
        string supportPlate = plate ?? state.PromotedPlate ?? string.Empty;
        int support = string.IsNullOrWhiteSpace(supportPlate)
            ? 0
            : state.Observations.Count(item => string.Equals(
                item.Plate,
                supportPlate,
                StringComparison.Ordinal));
        double averageConfidence = support == 0
            ? 0
            : state.Observations
                .Where(item => string.Equals(
                    item.Plate,
                    supportPlate,
                    StringComparison.Ordinal))
                .Average(item => item.Confidence);

        string signature = $"{status}|{plate}|{reason}|terminal={isTerminal}";
        bool isNew = !string.Equals(
            state.LastDecisionSignature,
            signature,
            StringComparison.Ordinal);
        state.LastDecisionSignature = signature;

        return new PlatePaddlePromotionDecision(
            status,
            plate,
            support,
            state.Observations.Count,
            averageConfidence,
            primaryValid,
            reason,
            isNew,
            isTerminal);
    }

    private static void ResetLockedPromotionForUnrelatedPrimary(
        CameraState state,
        string? primaryPlate,
        int minimumPlateLength,
        int maximumPlateLength)
    {
        if (state.IsTerminal ||
            string.IsNullOrWhiteSpace(state.PromotedPlate) ||
            !PlateOperationalFormatValidator.IsPlausible(
                primaryPlate,
                minimumPlateLength,
                maximumPlateLength))
        {
            return;
        }

        string normalizedCandidate =
            PlateOperationalFormatValidator.Normalize(state.PromotedPlate);
        string normalizedPrimary =
            PlateOperationalFormatValidator.Normalize(primaryPlate);

        if (PlateCanonicalTrackGate.AreEquivalent(
                normalizedCandidate,
                normalizedPrimary) ||
            PlatePaddleAmbiguityGuard.AreOQEquivalent(
                normalizedCandidate,
                normalizedPrimary) ||
            IsLikelyCrnnJitter(normalizedCandidate, normalizedPrimary))
        {
            return;
        }

        // Preserve the established next-vehicle contract: a clearly unrelated
        // plausible primary on the same scope starts fresh evidence. Long-range
        // CRNN strings that retain enough of the locked plate's character core
        // are treated as jitter and cannot reset the strict PP-OCR candidate.
        state.Observations.Clear();
        state.OQVotes.Clear();
        state.PromotedPlate = null;
        state.CandidateActivatedUtc = null;
        state.LastStrongEvidenceUtc = null;
        state.LastDecisionSignature = null;
        state.LastEvaluationUtc = default;
    }

    private static bool IsLikelyCrnnJitter(
        string candidate,
        string primary)
    {
        if (string.IsNullOrWhiteSpace(candidate) ||
            string.IsNullOrWhiteSpace(primary) ||
            Math.Abs(candidate.Length - primary.Length) > 3)
        {
            return false;
        }

        int minimumLength = Math.Min(candidate.Length, primary.Length);
        int requiredOverlap = Math.Max(3, (int)Math.Ceiling(
            minimumLength * 0.50));

        var remaining = new Dictionary<char, int>();
        foreach (char value in candidate)
        {
            remaining.TryGetValue(value, out int count);
            remaining[value] = count + 1;
        }

        int overlap = 0;
        foreach (char value in primary)
        {
            if (!remaining.TryGetValue(value, out int count) || count <= 0)
                continue;

            overlap++;
            if (count == 1)
                remaining.Remove(value);
            else
                remaining[value] = count - 1;
        }

        return overlap >= requiredOverlap;
    }

    private static void Prune(
        CameraState state,
        DateTime nowUtc,
        double observationWindowSeconds)
    {
        observationWindowSeconds = Math.Max(1.0, observationWindowSeconds);
        DateTime cutoff = nowUtc.AddSeconds(-observationWindowSeconds);
        state.Observations.RemoveAll(item => item.TimestampUtc < cutoff);

        if (state.Observations.Count == 0 &&
            string.IsNullOrWhiteSpace(state.PromotedPlate) &&
            !state.IsTerminal)
        {
            state.LastDecisionSignature = null;
            state.LastStrongEvidenceUtc = null;
            state.OQVotes.Clear();
        }
    }

    private static string FormatOQEvidence(CameraState state)
    {
        if (state.OQVotes.Count == 0)
            return "oq-variants=none";

        return "oq-variants=" + string.Join(
            ",",
            state.OQVotes
                .OrderBy(item => item.Key)
                .Select(item =>
                    $"index{item.Key}:O{item.Value.OVotes}/Q{item.Value.QVotes}"));
    }

    private sealed class CameraState
    {
        public object Sync { get; } = new();
        public List<Observation> Observations { get; } = new();
        public Dictionary<int, MutableOQVote> OQVotes { get; } = new();
        public DateTime LastEvaluationUtc { get; set; }
        public DateTime? MissingSinceUtc { get; set; }
        public string? PromotedPlate { get; set; }
        public DateTime? CandidateActivatedUtc { get; set; }
        public DateTime? LastStrongEvidenceUtc { get; set; }
        public PlatePaddlePromotionStatus? TerminalStatus { get; set; }
        public string? TerminalPlate { get; set; }
        public string? TerminalReason { get; set; }
        public DateTime? TerminalUtc { get; set; }
        public string? LastDecisionSignature { get; set; }

        public bool IsTerminal => TerminalStatus.HasValue;
        public bool HasOQConflict => OQVotes.Values.Any(vote =>
            vote.OVotes > 0 && vote.QVotes > 0);
    }

    private sealed class MutableOQVote
    {
        public int OVotes { get; set; }
        public int QVotes { get; set; }
    }

    private sealed record Observation(
        string Plate,
        double Confidence,
        int VariantVotes,
        DateTime TimestampUtc);
}

public static class PlateOperationalFormatValidator
{
    public static string Normalize(string? value) =>
        new((value ?? string.Empty)
            .Where(c => char.IsAsciiLetter(c) || char.IsAsciiDigit(c))
            .Select(char.ToUpperInvariant)
            .ToArray());

    public static bool IsPlausible(
        string? value,
        int minimumLength = 6,
        int maximumLength = 8)
    {
        minimumLength = Math.Max(4, minimumLength);
        maximumLength = Math.Max(minimumLength, maximumLength);
        string text = Normalize(value);

        // U20.5: Pakistani motorcycle plates commonly use a compact
        // alphabetic prefix followed by three or four digits (for example
        // NP993). Accept that conservative shape even when the general car
        // policy is configured with a six-character minimum.
        if (IsCompactMotorcycleFormat(text, maximumLength))
            return true;

        return text.Length >= minimumLength &&
            text.Length <= maximumLength &&
            text.Any(char.IsAsciiLetterUpper) &&
            text.Any(char.IsAsciiDigit);
    }

    public static bool IsCompactMotorcycleFormat(
        string? value,
        int maximumLength = 8)
    {
        string text = Normalize(value);
        maximumLength = Math.Max(5, maximumLength);
        if (text.Length < 5 || text.Length > Math.Min(7, maximumLength))
            return false;

        int letterCount = text.TakeWhile(char.IsAsciiLetterUpper).Count();
        int digitCount = text.Length - letterCount;
        return letterCount is >= 1 and <= 3 &&
            digitCount is >= 3 and <= 4 &&
            text.Skip(letterCount).All(char.IsAsciiDigit);
    }
}

public enum PlatePaddlePromotionStatus
{
    None,
    Pending,
    Promoted,
    Conflict,
    ReviewRequired,
    Expired
}

public sealed record PlatePaddlePromotionDecision(
    PlatePaddlePromotionStatus Status,
    string? PlateText,
    int Support,
    int ObservationCount,
    double AverageConfidence,
    bool PrimaryIsPlausible,
    string Reason,
    bool IsNewDecision,
    bool IsTerminal = false)
{
    public static PlatePaddlePromotionDecision None(bool primaryIsPlausible) =>
        new(
            PlatePaddlePromotionStatus.None,
            null,
            0,
            0,
            0,
            primaryIsPlausible,
            "no-strong-shadow-evidence",
            false,
            false);
}

public sealed record PlatePaddleEvidenceAssessment(
    bool IsStrong,
    string NormalizedPlate,
    int VariantVotes,
    double Confidence,
    string Reason)
{
    public static PlatePaddleEvidenceAssessment Strong(
        string normalizedPlate,
        int variantVotes,
        double confidence) =>
        new(
            true,
            normalizedPlate,
            variantVotes,
            Math.Clamp(confidence, 0, 1),
            "strong-exact-evidence");

    public static PlatePaddleEvidenceAssessment Rejected(
        string normalizedPlate,
        string reason,
        int variantVotes = 0,
        double confidence = 0) =>
        new(
            false,
            normalizedPlate,
            Math.Max(0, variantVotes),
            Math.Clamp(confidence, 0, 1),
            reason);
}

/// <summary>
/// An O inside the alphabetic prefix can be a genuine O or a Q-to-O OCR
/// error. Such a candidate must pass multi-frame glyph or authoritative
/// identity checks before it may become operational.
/// </summary>
public static class PlatePaddleAmbiguityGuard
{
    public static bool HasPotentialOQAmbiguity(string? value) =>
        PotentialOQIndices(value).Count > 0;

    public static IReadOnlyList<int> PotentialOQIndices(string? value)
    {
        string text = PlateOperationalFormatValidator.Normalize(value);
        int prefixLength = text.TakeWhile(char.IsAsciiLetterUpper).Count();

        return Enumerable.Range(0, prefixLength)
            .Where(index => text[index] == 'O')
            .ToArray();
    }

    public static bool AreOQEquivalent(string? left, string? right)
    {
        string a = PlateOperationalFormatValidator.Normalize(left);
        string b = PlateOperationalFormatValidator.Normalize(right);
        if (a.Length == 0 || a.Length != b.Length)
            return false;

        int differences = 0;
        for (int index = 0; index < a.Length; index++)
        {
            if (a[index] == b[index])
                continue;

            bool oq = (a[index] == 'O' && b[index] == 'Q') ||
                (a[index] == 'Q' && b[index] == 'O');
            if (!oq)
                return false;

            differences++;
        }

        return differences > 0;
    }
}

public sealed record PlatePaddleOQVote(int OVotes, int QVotes);

public sealed record PlatePaddleVariantOQEvidence(
    IReadOnlyDictionary<int, PlatePaddleOQVote> Votes)
{
    private static readonly Regex VariantsPattern = new(
        @"variants=\[(?<items>.*)\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static PlatePaddleVariantOQEvidence Parse(
        string candidate,
        string? detail)
    {
        string normalizedCandidate =
            PlateOperationalFormatValidator.Normalize(candidate);
        IReadOnlyList<int> candidateIndices =
            PlatePaddleAmbiguityGuard.PotentialOQIndices(
                normalizedCandidate);
        if (candidateIndices.Count == 0 ||
            string.IsNullOrWhiteSpace(detail))
        {
            return new PlatePaddleVariantOQEvidence(
                new Dictionary<int, PlatePaddleOQVote>());
        }

        Match match = VariantsPattern.Match(detail);
        if (!match.Success)
        {
            return new PlatePaddleVariantOQEvidence(
                new Dictionary<int, PlatePaddleOQVote>());
        }

        var mutable = candidateIndices.ToDictionary(
            index => index,
            _ => new[] { 0, 0 });

        foreach (string item in match.Groups["items"].Value.Split(','))
        {
            int colon = item.IndexOf(':');
            int at = item.IndexOf('@');
            if (colon < 0 || at <= colon)
                continue;

            string variantText = PlateOperationalFormatValidator.Normalize(
                item[(colon + 1)..at]);
            if (variantText.Length != normalizedCandidate.Length)
                continue;

            foreach (int index in candidateIndices)
            {
                bool otherCharactersMatch = true;
                for (int position = 0;
                    position < normalizedCandidate.Length;
                    position++)
                {
                    if (position == index)
                        continue;

                    if (normalizedCandidate[position] != variantText[position])
                    {
                        otherCharactersMatch = false;
                        break;
                    }
                }

                if (!otherCharactersMatch)
                    continue;

                if (variantText[index] == 'O')
                    mutable[index][0]++;
                else if (variantText[index] == 'Q')
                    mutable[index][1]++;
            }
        }

        return new PlatePaddleVariantOQEvidence(
            mutable.ToDictionary(
                item => item.Key,
                item => new PlatePaddleOQVote(
                    item.Value[0],
                    item.Value[1])));
    }
}
