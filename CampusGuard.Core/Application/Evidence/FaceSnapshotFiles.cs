using System.Globalization;
using System.Text.RegularExpressions;

namespace CampusGuard.Core.Application.Evidence;

/// <summary>Published face evidence basenames; never staging files or paths.</summary>
public static partial class FaceSnapshotFiles
{
    public static bool IsSupported(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains("..") || name.Contains('%') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.IndexOfAny(['/', '\\', ':']) >= 0 ||
            !name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)) return false;
        // Preserve existing authorized Unknown/Known legacy names.
        if (name.StartsWith("unknown_", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("match_", StringComparison.OrdinalIgnoreCase)) return true;
        // Review's identity field is generated from box coordinates, never a person.
        // Before P4.1 these names had no GUID; both actual production formats remain readable.
        var match = ReviewName().Match(name);
        return match.Success && DateTime.TryParseExact(match.Groups["time"].Value,
            "yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    }

    [GeneratedRegex(@"\Areview_.+_(?<time>[0-9]{8}_[0-9]{6}_[0-9]{3})_coverage-review--?[0-9]+--?[0-9]+(?:_[0-9a-f]{32})?\.jpg\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex ReviewName();
}
