using CampusGuard.Core.Domain.AI;

namespace CampusGuard.Core.Application.Persons;

/// <summary>
/// Stable on-disk identity for enrollment folders. The numeric PersonId is
/// authoritative; the display-name segment is decorative and may become stale
/// after a person is renamed without breaking recognition. Legacy name-only
/// folders remain parseable so the gallery can migrate them safely.
/// </summary>
public static class EnrollmentFolderIdentity
{
    private const string Prefix = "person-";
    private const string Separator = " - ";
    private const string VipSuffix = "[VIP]";
    private const string BlacklistSuffix = "[BLACKLIST]";

    public sealed record FolderInfo(
        int? PersonId,
        string DisplayName,
        string Category,
        bool IsCanonical);

    public static FolderInfo Parse(string folderName)
    {
        string trimmed = (folderName ?? string.Empty).Trim();
        var (withoutCategory, category) = StripCategory(trimmed);

        if (withoutCategory.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            string remainder = withoutCategory[Prefix.Length..];
            int separatorIndex = remainder.IndexOf(Separator, StringComparison.Ordinal);
            string idText = separatorIndex >= 0 ? remainder[..separatorIndex] : remainder;

            if (int.TryParse(idText.Trim(), out int personId) && personId > 0)
            {
                string displayName = separatorIndex >= 0
                    ? remainder[(separatorIndex + Separator.Length)..].Trim()
                    : string.Empty;

                return new FolderInfo(personId, displayName, category, true);
            }
        }

        return new FolderInfo(null, withoutCategory.Trim(), category, false);
    }

    public static string Build(int personId, string displayName, string category)
    {
        if (personId <= 0)
            throw new ArgumentOutOfRangeException(nameof(personId));

        string safeName = SanitizeDisplayName(displayName);
        string suffix = CategorySuffix(category);
        return $"{Prefix}{personId:D8}{Separator}{safeName}{suffix}";
    }

    public static string StableSourceKey(int personId, string fileName)
    {
        if (personId <= 0)
            throw new ArgumentOutOfRangeException(nameof(personId));

        return $"{Prefix}{personId:D8}/{Path.GetFileName(fileName)}";
    }

    public static string? FindDirectory(string enrollRoot, int personId)
    {
        if (personId <= 0 || !Directory.Exists(enrollRoot))
            return null;

        return Directory.GetDirectories(enrollRoot)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(path => Parse(Path.GetFileName(path)).PersonId == personId);
    }

    public static string? FindLegacyDirectory(string enrollRoot, string displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName) || !Directory.Exists(enrollRoot))
            return null;

        var matches = Directory.GetDirectories(enrollRoot)
            .Where(path =>
            {
                var info = Parse(Path.GetFileName(path));
                return !info.IsCanonical &&
                    info.DisplayName.Equals(displayName, StringComparison.OrdinalIgnoreCase);
            })
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .Take(2)
            .ToList();

        return matches.Count == 1 ? matches[0] : null;
    }

    public static string GetCategoryFromDirectory(string? directory)
    {
        return string.IsNullOrWhiteSpace(directory)
            ? PersonCategory.Normal
            : Parse(Path.GetFileName(directory)).Category;
    }

    public static string ResolveDirectoryForWrite(
        string enrollRoot, int personId, string displayName, string category)
    {
        Directory.CreateDirectory(enrollRoot);

        var canonicalMatches = Directory.GetDirectories(enrollRoot)
            .Where(path => Parse(Path.GetFileName(path)).PersonId == personId)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (canonicalMatches.Count > 1)
        {
            throw new InvalidOperationException(
                $"PersonId {personId} has multiple enrollment folders. " +
                "Merge them before adding more photos.");
        }

        if (canonicalMatches.Count == 1)
            return canonicalMatches[0];

        var legacyMatches = Directory.GetDirectories(enrollRoot)
            .Where(path =>
            {
                var info = Parse(Path.GetFileName(path));
                return !info.IsCanonical &&
                    info.DisplayName.Equals(displayName, StringComparison.OrdinalIgnoreCase);
            })
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (legacyMatches.Count > 1)
        {
            throw new InvalidOperationException(
                $"'{displayName}' has multiple legacy enrollment folders. " +
                "Merge them before adding more photos.");
        }

        string target = Path.Combine(enrollRoot, Build(personId, displayName, category));

        if (legacyMatches.Count == 1)
        {
            Directory.Move(legacyMatches[0], target);
            return target;
        }

        Directory.CreateDirectory(target);
        return target;
    }

    private static (string Name, string Category) StripCategory(string value)
    {
        if (value.EndsWith(VipSuffix, StringComparison.OrdinalIgnoreCase))
            return (value[..^VipSuffix.Length].Trim(), PersonCategory.Vip);

        if (value.EndsWith(BlacklistSuffix, StringComparison.OrdinalIgnoreCase))
            return (value[..^BlacklistSuffix.Length].Trim(), PersonCategory.Blacklist);

        return (value, PersonCategory.Normal);
    }

    private static string CategorySuffix(string category)
    {
        if (category.Equals(PersonCategory.Vip, StringComparison.OrdinalIgnoreCase))
            return " " + VipSuffix;

        if (category.Equals(PersonCategory.Blacklist, StringComparison.OrdinalIgnoreCase))
            return " " + BlacklistSuffix;

        return string.Empty;
    }

    private static string SanitizeDisplayName(string value)
    {
        string name = string.IsNullOrWhiteSpace(value) ? "Person" : value.Trim();
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        string safe = new string(chars).Trim().TrimEnd('.');
        return safe.Length == 0 ? "Person" : safe;
    }
}
