namespace CampusGuard.VisionWorker.Configuration;

/// <summary>
/// Multi-camera configuration ("MultiCamera" section). When the Cameras
/// list is empty the worker falls back to the legacy single-camera
/// "CameraSettings" section, so existing deployments keep working with
/// no config change. Global timing values (FrameIntervalMs,
/// ReconnectDelaySeconds, MaxConsecutiveFrameFailures) always come from
/// CameraSettings and apply to every pipeline.
/// </summary>
public class MultiCameraSettings
{
    public const string SectionName = "MultiCamera";

    public List<CameraConfig> Cameras { get; set; } = new();
}
