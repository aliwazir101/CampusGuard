namespace CampusGuard.Core.Application.Vehicles;

/// <summary>
/// The ONE place that defines what a valid plate-watchlist entry is and
/// how plate text is normalized for matching. The web commands and the
/// VisionWorker's PlateWatchlistService both use these rules, so
/// "LEB-5700", "leb 5700" and "LEB5700" always collapse to the same key
/// no matter which side touched them.
/// </summary>
public static class PlateWatchRules
{
    public const string Vip = "VIP";
    public const string Blacklist = "Blacklist";

    public static readonly string[] Categories = { Vip, Blacklist };

    /// <summary>Matching key: letters and digits only, upper-cased.</summary>
    public static string Normalize(string? plate)
    {
        if (string.IsNullOrEmpty(plate)) return "";

        var chars = plate
            .Where(char.IsLetterOrDigit)
            .Select(char.ToUpperInvariant)
            .ToArray();

        return new string(chars);
    }

    /// <summary>
    /// Maps any-cased category text to its canonical form, or null when
    /// it is not a known category.
    /// </summary>
    public static string? CanonicalCategory(string? category)
    {
        if (string.IsNullOrWhiteSpace(category)) return null;
        foreach (var c in Categories)
            if (string.Equals(c, category.Trim(), StringComparison.OrdinalIgnoreCase))
                return c;
        return null;
    }

    /// <summary>Returns an error message, or null when the entry is valid.</summary>
    public static string? Validate(string? plate, string? category)
    {
        if (Normalize(plate).Length == 0)
            return "Plate number is required (letters and digits).";
        if (CanonicalCategory(category) == null)
            return $"Category must be one of: {string.Join(", ", Categories)}.";
        return null;
    }
}
