using CampusGuard.Core.Application.Vehicles;
using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.VisionWorker.Pipeline;

/// <summary>
/// U19.1: reconciles a consensus-verified OCR plate against authoritative
/// registered-vehicle and plate-watchlist keys. Correction is deliberately
/// conservative: only one same-length substitution from a known OCR-confusion
/// family is allowed, the candidate must be unique, and an exact known plate
/// always wins. No global O/Q replacement is ever performed.
/// </summary>
public static class PlateIdentityResolver
{
    private static readonly string[] ConfusionFamilies =
    {
        "OQ0",
        "B8",
        "A4",
        "G6",
        "S59",
        "I1L",
        "Z2",
        "E3",
        "T7"
    };

    public static PlateIdentityResolution Resolve(
        string? rawPlate,
        IEnumerable<RegisteredVehicle>? registeredVehicles,
        IEnumerable<PlateWatchEntry>? watchlistEntries,
        DateTime utcNow)
    {
        string raw = PlateWatchRules.Normalize(rawPlate);
        if (raw.Length == 0)
        {
            return PlateIdentityResolution.Unchanged(
                raw,
                "empty-normalized-read");
        }

        var known = new Dictionary<string, HashSet<string>>(
            StringComparer.Ordinal);

        foreach (RegisteredVehicle vehicle in registeredVehicles ??
                     Enumerable.Empty<RegisteredVehicle>())
        {
            if (!IsActiveRegistration(vehicle, utcNow))
                continue;

            AddKnown(
                known,
                string.IsNullOrWhiteSpace(vehicle.PlateKey)
                    ? vehicle.Plate
                    : vehicle.PlateKey,
                "Registered vehicle");
        }

        foreach (PlateWatchEntry entry in watchlistEntries ??
                     Enumerable.Empty<PlateWatchEntry>())
        {
            AddKnown(
                known,
                string.IsNullOrWhiteSpace(entry.PlateKey)
                    ? entry.Plate
                    : entry.PlateKey,
                "Plate watchlist");
        }

        if (known.TryGetValue(raw, out HashSet<string>? exactSources))
        {
            return PlateIdentityResolution.Exact(
                raw,
                JoinSources(exactSources));
        }

        var matches = known
            .Where(item => IsSingleAmbiguousSubstitution(raw, item.Key))
            .OrderBy(item => item.Key, StringComparer.Ordinal)
            .ToArray();

        if (matches.Length == 0)
        {
            return PlateIdentityResolution.Unchanged(
                raw,
                "no-unique-authoritative-candidate");
        }

        if (matches.Length > 1)
        {
            return PlateIdentityResolution.Ambiguous(
                raw,
                matches.Select(item => item.Key).ToArray());
        }

        KeyValuePair<string, HashSet<string>> match = matches[0];
        int differingIndex = FirstDifference(raw, match.Key);
        string substitution = differingIndex >= 0
            ? $"{raw[differingIndex]}/{match.Key[differingIndex]}"
            : "one-character";

        return PlateIdentityResolution.Resolved(
            raw,
            match.Key,
            JoinSources(match.Value),
            $"unique-authoritative-{substitution}-reconciliation");
    }

    internal static bool IsSingleAmbiguousSubstitution(
        string left,
        string right)
    {
        if (left.Length == 0 || left.Length != right.Length)
            return false;

        int differences = 0;
        for (int index = 0; index < left.Length; index++)
        {
            char a = char.ToUpperInvariant(left[index]);
            char b = char.ToUpperInvariant(right[index]);

            if (a == b)
                continue;

            differences++;
            if (differences > 1 || !AreConfusable(a, b))
                return false;
        }

        return differences == 1;
    }

    internal static bool AreConfusable(char left, char right)
    {
        if (left == right)
            return true;

        return ConfusionFamilies.Any(family =>
            family.Contains(left) && family.Contains(right));
    }

    private static bool IsActiveRegistration(
        RegisteredVehicle vehicle,
        DateTime utcNow)
    {
        if (vehicle.ValidFromUtc.Date > utcNow.Date)
            return false;

        return string.Equals(
            RegisteredVehicleRules.EffectiveStatus(
                new RegisteredVehicleSnapshot(
                    vehicle.Status,
                    vehicle.ValidUntilUtc),
                utcNow),
            RegisteredVehicleRules.Active,
            StringComparison.Ordinal);
    }

    private static void AddKnown(
        IDictionary<string, HashSet<string>> known,
        string? plate,
        string source)
    {
        string key = PlateWatchRules.Normalize(plate);
        if (key.Length == 0)
            return;

        if (!known.TryGetValue(key, out HashSet<string>? sources))
        {
            sources = new HashSet<string>(StringComparer.Ordinal);
            known[key] = sources;
        }

        sources.Add(source);
    }

    private static string JoinSources(IEnumerable<string> sources) =>
        string.Join(" + ", sources.OrderBy(source => source, StringComparer.Ordinal));

    private static int FirstDifference(string left, string right)
    {
        for (int index = 0; index < Math.Min(left.Length, right.Length); index++)
        {
            if (left[index] != right[index])
                return index;
        }

        return -1;
    }
}

public sealed record PlateIdentityResolution(
    PlateIdentityResolutionStatus Status,
    string RawPlate,
    string ResolvedPlate,
    string Source,
    string Reason,
    IReadOnlyList<string> Candidates)
{
    public bool WasResolved =>
        Status == PlateIdentityResolutionStatus.Resolved &&
        !string.Equals(RawPlate, ResolvedPlate, StringComparison.Ordinal);

    public static PlateIdentityResolution Exact(
        string plate,
        string source) =>
        new(
            PlateIdentityResolutionStatus.ExactKnown,
            plate,
            plate,
            source,
            "exact-authoritative-match",
            Array.Empty<string>());

    public static PlateIdentityResolution Resolved(
        string raw,
        string resolved,
        string source,
        string reason) =>
        new(
            PlateIdentityResolutionStatus.Resolved,
            raw,
            resolved,
            source,
            reason,
            Array.Empty<string>());

    public static PlateIdentityResolution Ambiguous(
        string raw,
        IReadOnlyList<string> candidates) =>
        new(
            PlateIdentityResolutionStatus.Ambiguous,
            raw,
            raw,
            "Authoritative directory",
            "multiple-authoritative-candidates",
            candidates);

    public static PlateIdentityResolution Unchanged(
        string raw,
        string reason) =>
        new(
            PlateIdentityResolutionStatus.Unchanged,
            raw,
            raw,
            "OCR consensus",
            reason,
            Array.Empty<string>());
}

public enum PlateIdentityResolutionStatus
{
    Unchanged,
    ExactKnown,
    Resolved,
    Ambiguous
}
