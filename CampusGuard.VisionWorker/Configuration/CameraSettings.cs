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

    /// <summary>
    /// Caps OpenCV's internal thread pool. On many-core servers
    /// (dual-socket 36-core boxes) letting OpenCV fan tiny DNN forwards
    /// across EVERY core burns 100% CPU in pure threading overhead.
    /// 6-8 threads is the sweet spot for these models. 0 = OpenCV
    /// default (all cores - do not use on big servers).
    /// </summary>
    public int MaxCvThreads { get; set; } = 8;

    /// <summary>
    /// Run the ANPR (plate) pipeline only every Nth frame per camera.
    /// A car at a gate is visible for seconds; at ~7fps a stride of 3
    /// still gives 2+ plate attempts per second at a third of the CPU.
    /// 1 = every frame.
    /// </summary>
    public int AnprFrameStride { get; set; } = 3;

    /// <summary>
    /// Optional override for OPENCV_FFMPEG_CAPTURE_OPTIONS, as FFmpeg
    /// AVDictionary pairs in OpenCV's "key;value|key;value" format.
    /// Empty/null = built-in diagnostic default:
    /// rtsp_transport;tcp|timeout;5000000|buffer_size;1048576
    /// A machine-level environment variable set before launch still
    /// wins. Read once at startup - changing it needs a restart.
    /// </summary>
    public string? FfmpegCaptureOptions { get; set; }
}
