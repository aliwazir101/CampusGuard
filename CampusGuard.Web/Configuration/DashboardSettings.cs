namespace CampusGuard.Web.Configuration;

public class DashboardSettings
{
    public const string SectionName = "Dashboard";

    /// <summary>
    /// TRIAL-1b: the line under "CampusGuard" in the sidebar. A trial install
    /// sets it to the client's name, so a client never sees another client's.
    /// </summary>
    public const string SiteNameKey = "Dashboard:SiteName";

    /// <summary>Shown when <see cref="SiteNameKey"/> is not set or blank: what the KUST pilot has always shown.</summary>
    public const string DefaultSiteName = "KUST Security Operations";

    /// <summary>Longer values are cut to this many characters.</summary>
    public const int SiteNameMaxLength = 40;

    /// <summary>The sidebar's site line from <see cref="SiteNameKey"/>.</summary>
    public static string ResolveSiteName(IConfiguration? configuration) =>
        ResolveSiteName(configuration?[SiteNameKey]);

    /// <summary>
    /// Trimmed; blank means <see cref="DefaultSiteName"/>; cut at
    /// <see cref="SiteNameMaxLength"/> characters (never between the two halves
    /// of a surrogate pair). Blazor encodes it when it is drawn.
    /// </summary>
    public static string ResolveSiteName(string? configured)
    {
        string name = configured?.Trim() ?? "";
        if (name.Length == 0) return DefaultSiteName;
        if (name.Length <= SiteNameMaxLength) return name;

        int cut = SiteNameMaxLength;
        if (char.IsHighSurrogate(name[cut - 1])) cut--;
        return name[..cut].TrimEnd();
    }

    /// <summary>
    /// UI-PLAN P0 (owner decision D17): the line under the product name on the
    /// sign-in page. The site's name when <see cref="SiteNameKey"/> is set (trimmed
    /// and cut as the sidebar's), otherwise nothing: no default text there.
    /// </summary>
    public static string? SignInSiteLine(IConfiguration? configuration)
    {
        string? configured = configuration?[SiteNameKey];
        return string.IsNullOrWhiteSpace(configured) ? null : ResolveSiteName(configured);
    }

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
