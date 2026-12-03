namespace CampusGuard.Web.Configuration;

public class DashboardSettings
{
    public const string SectionName = "Dashboard";

    /// <summary>
    /// Full path to the worker's SQLite database (facerec.db). The
    /// dashboard only READS this file; the worker owns all writes.
    /// </summary>
    public string DatabasePath { get; set; } = "";

    /// <summary>
    /// Folder containing unknown-face snapshots. Leave empty to use
    /// [database folder]\unknown, which is where the worker saves them.
    /// </summary>
    public string SnapshotsPath { get; set; } = "";

    /// <summary>Auto-refresh interval for the live pages.</summary>
    public int RefreshSeconds { get; set; } = 3;

    /// <summary>
    /// Shows the RFID/door simulator panels. Keep FALSE against a real
    /// database - the buttons write real access-log rows. Enable only
    /// for UI demos (pair with UseMockDatabase=true).
    /// </summary>
    public bool ShowDemoPanels { get; set; } = false;

    public string ResolveSnapshotsPath()
    {
        if (!string.IsNullOrWhiteSpace(SnapshotsPath))
            return SnapshotsPath;

        string dir = Path.GetDirectoryName(DatabasePath) ?? "";
        return Path.Combine(dir, "unknown");
    }

    public string ResolveEnrollPath()
    {
        string dir = Path.GetDirectoryName(DatabasePath) ?? "";
        string parent = Path.GetDirectoryName(dir) ?? "";
        return Path.Combine(parent, "Enroll");
    }

    /// <summary>
    /// Folder containing event evidence clips: [database folder]\clips,
    /// which is where the worker saves them.
    /// </summary>
    public string ResolveClipsPath()
    {
        string dir = Path.GetDirectoryName(DatabasePath) ?? "";
        return Path.Combine(dir, "clips");
    }

    public string ResolvePlatesPath()
    {
        string dir = Path.GetDirectoryName(DatabasePath) ?? "";
        return Path.Combine(dir, "plates");
    }
}
