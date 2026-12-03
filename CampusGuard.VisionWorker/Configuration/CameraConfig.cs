namespace CampusGuard.VisionWorker.Configuration;

/// <summary>One camera in multi-camera mode.</summary>
public class CameraConfig
{
    /// <summary>
    /// Stable database identity. Zero is reserved for legacy appsettings
    /// seed entries before they are persisted.
    /// </summary>
    public int Id { get; set; }

    /// <summary>Shown on the preview window, in logs and on events.</summary>
    public string Name { get; set; } = "Camera";

    /// <summary>
    /// Device index ("0", "1", ...) for USB cameras, or a stream URL for
    /// IP cameras (rtsp://user:pass@ip:554/..., http://...).
    /// </summary>
    public string Source { get; set; } = "0";

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Debug preview window for this camera. Useful for 1-2 cameras while
    /// testing; keep false in production (the dashboard is the viewer,
    /// and ImShow cannot render under a Windows Service).
    /// </summary>
    public bool ShowPreview { get; set; } = false;

    /// <summary>Recorded on events from this camera: Entry or Exit.</summary>
    public string Direction { get; set; } = "Entry";

    /// <summary>
    /// What this camera analyzes: "Face" (default - face recognition
    /// only), "Plate" (license-plate recognition only), or "Both".
    /// </summary>
    public string Purpose { get; set; } = "Face";

    /// <summary>
    /// The camera's SECURITY role (EventTaxonomy.CameraOperationalPurpose):
    /// decides whether its face events are formal Access events or plain
    /// Observations. Purpose above only selects the AI pipelines.
    /// </summary>
    public string OperationalPurpose { get; set; } = "Observation";

    /// <summary>
    /// Explicit opt-in for formal Entry/Exit generation (FaceAccess
    /// terminals). Normal CCTV stays false.
    /// </summary>
    public bool IsEntryExitSource { get; set; }

    /// <summary>
    /// For AccessVerification cameras: the reader/access-point id this
    /// camera watches (correlation pairing).
    /// </summary>
    public string AssociatedAccessPointId { get; set; } = "";

    /// <summary>
    /// Restricted-area assignment mirrored from the camera registry.
    /// It participates in runtime configuration reconciliation.
    /// </summary>
    public int? RestrictedAreaId { get; set; }

    /// <summary>
    /// Explicit door-controller mapping mirrored from the camera registry.
    /// </summary>
    public string DoorControllerId { get; set; } = "";
}
