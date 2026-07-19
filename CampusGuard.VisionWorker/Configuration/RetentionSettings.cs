namespace CampusGuard.VisionWorker.Configuration;

/// <summary>
/// Storage retention for evidence files. Match snapshots save on EVERY
/// known event (30s cooldown = up to ~2 files/min per person per camera),
/// so without pruning the data folder grows unbounded. Rows in the
/// database (AccessLogs/PlateEvents) are deliberately NOT touched - audit
/// history retention is a policy decision for the institution, files are
/// an operational one.
/// </summary>
public class RetentionSettings
{
    public const string SectionName = "Retention";

    /// <summary>Master switch. False = the service idles and deletes nothing.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Days to keep face/plate snapshots (unknown_*, match_*, plate_*).
    /// </summary>
    public int SnapshotRetentionDays { get; set; } = 30;

    /// <summary>Days to keep evidence clips (*.mp4).</summary>
    public int ClipRetentionDays { get; set; } = 30;

    /// <summary>How often the sweep runs.</summary>
    public int SweepIntervalHours { get; set; } = 6;
}
