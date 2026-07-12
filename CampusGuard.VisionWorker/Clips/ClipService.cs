using System.Collections.Concurrent;
using CampusGuard.VisionWorker.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenCvSharp;

namespace CampusGuard.VisionWorker.Clips;

/// <summary>
/// Rolling pre/post event video recorder. Camera producers push their
/// already-encoded JPEG frames into a small per-camera in-memory ring
/// (a few MB); when an alert event fires, Trigger reserves a file name
/// immediately (so the access log is born with its ClipFile) and the
/// surrounding window is assembled into an MP4 on a background task -
/// camera pipelines never block on video encoding.
/// </summary>
public class ClipService
{
    private sealed class CameraBuffer
    {
        public readonly object Sync = new();
        public readonly List<(DateTime Utc, byte[] Jpeg)> Frames = new();
        public DateTime LastTriggerUtc = DateTime.MinValue;
    }

    private readonly ILogger<ClipService> _logger;
    private readonly RecognitionSettings _recognition;
    private readonly ConcurrentDictionary<string, CameraBuffer> _buffers =
        new(StringComparer.Ordinal);
    private readonly string _clipsDir;

    public ClipService(
        ILogger<ClipService> logger,
        IOptions<RecognitionSettings> recognitionOptions)
    {
        _logger = logger;
        _recognition = recognitionOptions.Value;

        string dbPath = _recognition.DatabasePath;
        if (!Path.IsPathRooted(dbPath))
            dbPath = Path.Combine(AppContext.BaseDirectory, dbPath);

        string dir = Path.GetDirectoryName(dbPath) ?? AppContext.BaseDirectory;
        _clipsDir = Path.Combine(dir, "clips");
    }

    /// <summary>Producer feed: stores the camera's own JPEG bytes (no re-encode).</summary>
    public void Push(string cameraName, byte[] jpegBytes, DateTime utc)
    {
        if (!_recognition.ClipsEnabled || jpegBytes.Length == 0)
            return;

        try
        {
            var buffer = _buffers.GetOrAdd(cameraName, _ => new CameraBuffer());

            double keepSeconds =
                Math.Max(_recognition.ClipPreSeconds, 0) +
                Math.Max(_recognition.ClipPostSeconds, 0) + 3;

            lock (buffer.Sync)
            {
                buffer.Frames.Add((utc, jpegBytes));

                while (buffer.Frames.Count > 0 &&
                       (utc - buffer.Frames[0].Utc).TotalSeconds > keepSeconds)
                {
                    buffer.Frames.RemoveAt(0);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Clip buffer push failed for {Camera}.", cameraName);
        }
    }

    /// <summary>
    /// Reserves and returns the clip file name for an event (null when
    /// clips are disabled or the per-camera clip cooldown is active).
    /// Assembly runs in the background.
    /// </summary>
    public string? Trigger(string cameraName, string reason)
    {
        if (!_recognition.ClipsEnabled)
            return null;

        var buffer = _buffers.GetOrAdd(cameraName, _ => new CameraBuffer());
        var now = DateTime.UtcNow;

        lock (buffer.Sync)
        {
            if ((now - buffer.LastTriggerUtc).TotalSeconds < _recognition.ClipCooldownSeconds)
                return null;

            buffer.LastTriggerUtc = now;
        }

        string fileName = $"{Sanitize(cameraName)}_{now:yyyyMMdd_HHmmss}_{reason}.mp4";

        _ = Task.Run(() => AssembleAsync(cameraName, buffer, now, fileName));

        return fileName;
    }

    private async Task AssembleAsync(
        string cameraName, CameraBuffer buffer, DateTime eventUtc, string fileName)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(_recognition.ClipPostSeconds, 0)));

            var from = eventUtc.AddSeconds(-Math.Max(_recognition.ClipPreSeconds, 0));
            var to = eventUtc.AddSeconds(Math.Max(_recognition.ClipPostSeconds, 0));

            (DateTime Utc, byte[] Jpeg)[] frames;

            lock (buffer.Sync)
            {
                frames = buffer.Frames
                    .Where(f => f.Utc >= from && f.Utc <= to)
                    .ToArray();
            }

            if (frames.Length < 5)
            {
                _logger.LogWarning(
                    "Clip skipped for {Camera}: only {Count} buffered frame(s).",
                    cameraName, frames.Length);
                return;
            }

            double duration = (frames[^1].Utc - frames[0].Utc).TotalSeconds;
            double fps = duration > 0.2
                ? Math.Clamp(frames.Length / duration, 5, 30)
                : 15;

            using var first = Cv2.ImDecode(frames[0].Jpeg, ImreadModes.Color);

            if (first.Empty())
                return;

            var size = new Size(first.Width, first.Height);

            Directory.CreateDirectory(_clipsDir);
            string path = Path.Combine(_clipsDir, fileName);

            // H264 needs the openh264 DLL which the OpenCvSharp Windows
            // runtime does NOT bundle - the writer silently fails and no
            // clip is written. MP4V is the proven codec here; clips play
            // in Media Player/VLC. (Browser-inline H.264 = later, with
            // the openh264 binary shipped alongside.)
            using (var writer = new VideoWriter(path, FourCC.MP4V, fps, size))
            {
                if (!writer.IsOpened())
                {
                    _logger.LogWarning("Clip writer could not open {Path}.", path);
                    return;
                }

                foreach (var (_, jpeg) in frames)
                {
                    using var mat = Cv2.ImDecode(jpeg, ImreadModes.Color);

                    if (mat.Empty())
                        continue;

                    if (mat.Width != size.Width || mat.Height != size.Height)
                    {
                        using var resized = new Mat();
                        Cv2.Resize(mat, resized, size);
                        writer.Write(resized);
                    }
                    else
                    {
                        writer.Write(mat);
                    }
                }
            }

            _logger.LogInformation(
                "Event clip saved: {Path} ({Frames} frames, {Fps:F0} fps)",
                path, frames.Length, fps);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to assemble event clip for {Camera}.", cameraName);
        }
    }

    private static string Sanitize(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();

        var chars = value
            .Select(c => invalid.Contains(c) || c == ' ' ? '-' : c)
            .ToArray();

        string result = new string(chars).Trim('-');

        return result.Length == 0 ? "camera" : result;
    }
}
