using CampusGuard.Infrastructure.Common;

namespace CampusGuard.Infrastructure.Diagnostics;

public static class DiagnosticLogPath
{
    // SEC-1 (D8 addition 5): diagnostic logs are kept 90 days by the loggers'
    // own rolling retention (Serilog time limit in the Worker, day-roll
    // cleanup in the Web). This was 14 files/days before SEC-1.
    public const int DefaultRetentionDays = 90;
    public static TimeSpan DefaultRetention => TimeSpan.FromDays(DefaultRetentionDays);

    /// <summary>
    /// Uses the same machine-portable data root as the database:
    /// D:\CampusGuardData\Data\facerec.db -> D:\CampusGuardData\Logs.
    /// CAMPUSGUARD_LOG_DIR is an explicit override. A permission or drive
    /// failure falls back without taking either security process down.
    /// </summary>
    public static string ResolveSharedDirectory(string? configuredDatabasePath)
    {
        string? overridePath = Environment.GetEnvironmentVariable("CAMPUSGUARD_LOG_DIR");
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            string expanded = PortablePath.Resolve(overridePath);
            if (TryEnsure(expanded, out var ensuredOverride))
                return ensuredOverride;
        }

        if (!string.IsNullOrWhiteSpace(configuredDatabasePath))
        {
            string resolvedDatabase = PortablePath.Resolve(configuredDatabasePath);
            string? dataDirectory = Path.GetDirectoryName(resolvedDatabase);
            string? dataRoot = string.IsNullOrWhiteSpace(dataDirectory)
                ? null
                : Directory.GetParent(dataDirectory)?.FullName;

            if (!string.IsNullOrWhiteSpace(dataRoot) &&
                TryEnsure(Path.Combine(dataRoot, "Logs"), out var ensuredDataRoot))
            {
                return ensuredDataRoot;
            }
        }

        string programData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "CampusGuard",
            "Logs");
        if (TryEnsure(programData, out var ensuredProgramData))
            return ensuredProgramData;

        string temp = Path.Combine(Path.GetTempPath(), "CampusGuard", "Logs");
        Directory.CreateDirectory(temp);
        return Path.GetFullPath(temp);
    }

    private static bool TryEnsure(string path, out string ensured)
    {
        try
        {
            Directory.CreateDirectory(path);
            ensured = Path.GetFullPath(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            ensured = string.Empty;
            return false;
        }
    }
}
