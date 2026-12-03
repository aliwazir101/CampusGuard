using System.Collections.Concurrent;

namespace CampusGuard.VisionWorker.Pipeline;

/// <summary>
/// U20.6 keeps the ANPR review queue useful without hiding operational OCR
/// evidence. Plate-like reads are always admitted. Repeated blank/noisy crops
/// are sampled conservatively per spatial track so difficult positives and
/// hard negatives remain auditable without flooding the dataset.
///
/// This gate affects diagnostic crop persistence only. It never changes PP-OCR
/// promotion, temporal consensus, watchlists, barriers or access decisions.
/// </summary>
public sealed class AnprDatasetAdmissionGate
{
    private readonly ConcurrentDictionary<string, DateTime> _lastHardExampleUtc =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTime> _lastExplorationUtc =
        new(StringComparer.OrdinalIgnoreCase);

    public void Reset(string scope)
    {
        _lastHardExampleUtc.TryRemove(scope, out _);
        _lastExplorationUtc.TryRemove(scope, out _);
    }

    public AnprDatasetAdmissionDecision Evaluate(
        string scopeKey,
        double detectorScore,
        int width,
        int height,
        double meanBrightness,
        double sharpness,
        string? primaryText,
        string? shadowText,
        double shadowConfidence,
        DateTime nowUtc,
        int minimumPlateLength = 6,
        int maximumPlateLength = 8,
        double hardExampleIntervalSeconds = 8,
        double explorationIntervalSeconds = 30)
    {
        scopeKey = string.IsNullOrWhiteSpace(scopeKey)
            ? "unknown-anpr-scope"
            : scopeKey.Trim();
        hardExampleIntervalSeconds = Math.Max(1, hardExampleIntervalSeconds);
        explorationIntervalSeconds = Math.Max(
            hardExampleIntervalSeconds,
            explorationIntervalSeconds);

        string normalizedShadow = PlateOperationalFormatValidator.Normalize(shadowText);
        string normalizedPrimary = PlateOperationalFormatValidator.Normalize(primaryText);

        if (PlateOperationalFormatValidator.IsPlausible(
                normalizedShadow,
                minimumPlateLength,
                maximumPlateLength))
        {
            return AnprDatasetAdmissionDecision.Admit(
                "plate-like-shadow-ocr",
                isSampledHardNegative: false);
        }

        if (PlateOperationalFormatValidator.IsPlausible(
                normalizedPrimary,
                minimumPlateLength,
                maximumPlateLength))
        {
            return AnprDatasetAdmissionDecision.Admit(
                "plate-like-primary-ocr",
                isSampledHardNegative: false);
        }

        double aspect = height <= 0 ? 0 : width / (double)height;
        bool geometryPlausible = width >= 50 &&
            height >= 26 &&
            aspect is >= 1.55 and <= 7.50;
        bool exposureUsable = meanBrightness is >= 22 and <= 235;
        bool detailUsable = sharpness >= 850;
        bool detectorStrong = detectorScore >= 0.86;
        bool partialMixedRead = normalizedShadow.Length >= 4 &&
            normalizedShadow.Any(char.IsAsciiLetterUpper) &&
            normalizedShadow.Any(char.IsAsciiDigit) &&
            shadowConfidence >= 0.70;

        bool hardExample = geometryPlausible &&
            exposureUsable &&
            detailUsable &&
            (detectorStrong || partialMixedRead);

        // Sampling classes are mutually exclusive. A crop identified as a
        // high-quality hard example must use only the hard-example budget.
        // Falling through to the exploration budget would admit the same
        // blank crop twice inside the eight-second hard-example window.
        if (hardExample)
        {
            if (TryPass(
                    _lastHardExampleUtc,
                    scopeKey,
                    nowUtc,
                    hardExampleIntervalSeconds))
            {
                return AnprDatasetAdmissionDecision.Admit(
                    partialMixedRead
                        ? "sampled-partial-ocr-hard-example"
                        : "sampled-high-quality-hard-example",
                    isSampledHardNegative: true);
            }

            return AnprDatasetAdmissionDecision.Suppress(
                "repeated-hard-example-within-sampling-window");
        }

        if (TryPass(
                _lastExplorationUtc,
                scopeKey,
                nowUtc,
                explorationIntervalSeconds))
        {
            return AnprDatasetAdmissionDecision.Admit(
                "sampled-exploration-crop",
                isSampledHardNegative: true);
        }

        string reason = !geometryPlausible
            ? $"repeated-non-plate-geometry:{width}x{height}:aspect={aspect:F2}"
            : !exposureUsable
                ? $"repeated-unusable-exposure:{meanBrightness:F1}"
                : !detailUsable
                    ? $"repeated-low-detail:{sharpness:F1}"
                    : $"repeated-weak-blank-candidate:{detectorScore:F2}";

        return AnprDatasetAdmissionDecision.Suppress(reason);
    }

    private static bool TryPass(
        ConcurrentDictionary<string, DateTime> timestamps,
        string key,
        DateTime nowUtc,
        double intervalSeconds)
    {
        while (true)
        {
            if (!timestamps.TryGetValue(key, out DateTime previous))
            {
                if (timestamps.TryAdd(key, nowUtc))
                    return true;
                continue;
            }

            if ((nowUtc - previous).TotalSeconds < intervalSeconds)
                return false;

            if (timestamps.TryUpdate(key, nowUtc, previous))
                return true;
        }
    }
}

public sealed record AnprDatasetAdmissionDecision(
    bool AdmitToDataset,
    bool IsSampledHardNegative,
    string Reason)
{
    public static AnprDatasetAdmissionDecision Admit(
        string reason,
        bool isSampledHardNegative) =>
        new(true, isSampledHardNegative, reason);

    public static AnprDatasetAdmissionDecision Suppress(string reason) =>
        new(false, false, reason);
}
