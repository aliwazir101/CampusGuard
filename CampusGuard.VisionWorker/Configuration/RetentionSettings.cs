namespace CampusGuard.VisionWorker.Configuration;

/// <summary>
/// SEC-1 retention (D8-D12): evidence FILES are deleted per category after
/// their own age; database rows are kept, their pointers cleared and
/// stamped EvidenceExpiredUtc. Active incident holds are never deleted.
/// Shipped OFF and in dry-run: enabling it is the owner's deployment
/// decision (docs/DEPLOYMENT.md). A value of 0 or less means "never delete
/// this category". Logs are not swept here: they roll after 90 days in the
/// loggers themselves (DiagnosticLogPath.DefaultRetentionDays).
/// </summary>
public class RetentionSettings
{
    public const string SectionName = "Retention";

    /// <summary>Master switch. False = no sweep ever runs.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// True = each sweep only counts what it would delete (log plus one
    /// RetentionDryRun audit row); nothing is deleted or changed.
    /// </summary>
    public bool DryRun { get; set; } = true;

    /// <summary>Known-person face crops (unknown\match_*.jpg).</summary>
    public int FaceMatchDays { get; set; } = 30;

    /// <summary>Unknown face crops and their full frames (unknown\unknown_*.jpg, unknown_full_*.jpg).</summary>
    public int UnknownFaceDays { get; set; } = 30;

    /// <summary>Coverage-review face crops (unknown\review_*.jpg).</summary>
    public int ReviewFaceDays { get; set; } = 30;

    /// <summary>ANPR plate crops (plates\plate_*.jpg).</summary>
    public int PlateCropDays { get; set; } = 30;

    /// <summary>Event clips (clips\*.mp4).</summary>
    public int ClipDays { get; set; } = 30;

    /// <summary>ANPR shadow crops, rejected/ROI overlays and shadow JSONL (anpr-shadow\).</summary>
    public int AnprDiagnosticsDays { get; set; } = 14;

    /// <summary>ANPR dataset exports (anpr-shadow\exports\*.zip).</summary>
    public int AnprExportDays { get; set; } = 7;

    /// <summary>Staging files a crash left behind (.face-*, .plate-*, .*.source.mp4).</summary>
    public int StagingOrphanHours { get; set; } = 24;

    /// <summary>How often the sweep runs (at least 1 hour).</summary>
    public int SweepIntervalHours { get; set; } = 6;

    /// <summary>Keys of the pre-SEC-1 section; they are ignored now.</summary>
    public static readonly string[] ObsoleteKeys = { "SnapshotRetentionDays", "ClipRetentionDays" };

    /// <summary>One line describing every setting, stored in the audit trail.</summary>
    public string Summary() =>
        $"Enabled={Enabled}; DryRun={DryRun}; FaceMatchDays={FaceMatchDays}; UnknownFaceDays={UnknownFaceDays}; " +
        $"ReviewFaceDays={ReviewFaceDays}; PlateCropDays={PlateCropDays}; ClipDays={ClipDays}; " +
        $"AnprDiagnosticsDays={AnprDiagnosticsDays}; AnprExportDays={AnprExportDays}; " +
        $"StagingOrphanHours={StagingOrphanHours}; SweepIntervalHours={SweepIntervalHours}";
}
