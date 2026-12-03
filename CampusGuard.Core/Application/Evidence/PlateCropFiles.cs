namespace CampusGuard.Core.Application.Evidence;

public static class PlateCropFiles
{
    public static bool IsSupported(string? name) => !string.IsNullOrWhiteSpace(name) &&
        name.Length <= 255 && !name.Contains("..") &&
        name.IndexOfAny(['/', '\\', ':', '%', '<', '>', '\"', '|', '?', '*']) < 0 &&
        !name.Any(char.IsControl) &&
        name.StartsWith("plate_", StringComparison.OrdinalIgnoreCase) &&
        name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase);
}
