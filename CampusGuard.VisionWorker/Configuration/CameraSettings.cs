namespace CampusGuard.VisionWorker.Configuration;

public class CameraSettings
{
    /// <summary>Configuration section name in appsettings.json.</summary>
    public const string SectionName = "CameraSettings";

    public string Source { get; set; } = "0";

    public string Name { get; set; } = "USB Camera";

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Shows the OpenCV preview window. Set to false when running as a
    /// Windows Service - ImShow cannot render in session 0.
    /// </summary>
    public bool ShowPreview { get; set; } = true;

    /// <summary>Delay between processed frames, in milliseconds.</summary>
    public int FrameIntervalMs { get; set; } = 30;

    /// <summary>Wait time before a reconnect attempt, in seconds.</summary>
    public int ReconnectDelaySeconds { get; set; } = 5;

    /// <summary>
    /// After this many consecutive null frames the stream is treated as
    /// dead and the worker reconnects.
    /// </summary>
    public int MaxConsecutiveFrameFailures { get; set; } = 60;
}
