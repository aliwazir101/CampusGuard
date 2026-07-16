using System.Collections.Concurrent;
using System.Diagnostics;
using CampusGuard.VisionWorker.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenCvSharp;

namespace CampusGuard.VisionWorker.Clips;

/// <summary>
/// Rolling pre/post event video recorder. Camera producers push their
/// already-encoded JPEG frames into a small per-camera in-memory ring.
/// Event clips are first assembled with OpenCV and then transcoded by
/// FFmpeg to browser-compatible H.264 MP4.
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
    /// Reserves and returns the clip file name for an event. Assembly and
    /// browser-compatible transcoding run in the background.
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
        string? sourcePath = null;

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

            string finalPath = Path.Combine(_clipsDir, fileName);
            sourcePath = Path.Combine(
                _clipsDir,
                $".{Path.GetFileNameWithoutExtension(fileName)}.{Guid.NewGuid():N}.source.mp4");

            // OpenCV's MP4V encoder is reliable for generating an intermediate
            // file, but modern browsers generally do not decode MPEG-4 Part 2.
            using (var writer = new VideoWriter(sourcePath, FourCC.MP4V, fps, size))
            {
                if (!writer.IsOpened())
                {
                    _logger.LogWarning("Clip writer could not open {Path}.", sourcePath);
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

            bool converted = await TranscodeForBrowserAsync(sourcePath, finalPath);

            if (!converted)
            {
                // Preserve the evidence even when FFmpeg is unavailable.
                // The file may still require VLC until FFmpeg is configured.
                File.Move(sourcePath, finalPath, true);
                sourcePath = null;

                _logger.LogWarning(
                    "Saved MP4V fallback clip because FFmpeg conversion failed: {Path}",
                    finalPath);
                return;
            }

            _logger.LogInformation(
                "Browser-compatible H.264 event clip saved: {Path} ({Frames} frames, {Fps:F0} fps)",
                finalPath, frames.Length, fps);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to assemble event clip for {Camera}.", cameraName);
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(sourcePath) && File.Exists(sourcePath))
            {
                try
                {
                    File.Delete(sourcePath);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Could not remove temporary clip {Path}.", sourcePath);
                }
            }
        }
    }

    private async Task<bool> TranscodeForBrowserAsync(string sourcePath, string finalPath)
    {
        string ffmpegPath = Environment.GetEnvironmentVariable("CAMPUSGUARD_FFMPEG_PATH") ?? "ffmpeg";

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };

            startInfo.ArgumentList.Add("-hide_banner");
            startInfo.ArgumentList.Add("-loglevel");
            startInfo.ArgumentList.Add("error");
            startInfo.ArgumentList.Add("-y");
            startInfo.ArgumentList.Add("-i");
            startInfo.ArgumentList.Add(sourcePath);
            startInfo.ArgumentList.Add("-an");
            startInfo.ArgumentList.Add("-c:v");
            startInfo.ArgumentList.Add("libx264");
            startInfo.ArgumentList.Add("-preset");
            startInfo.ArgumentList.Add("veryfast");
            startInfo.ArgumentList.Add("-crf");
            startInfo.ArgumentList.Add("23");
            startInfo.ArgumentList.Add("-pix_fmt");
            startInfo.ArgumentList.Add("yuv420p");
            startInfo.ArgumentList.Add("-vf");
            startInfo.ArgumentList.Add("scale=trunc(iw/2)*2:trunc(ih/2)*2");
            startInfo.ArgumentList.Add("-movflags");
            startInfo.ArgumentList.Add("+faststart");
            startInfo.ArgumentList.Add(finalPath);

            using var process = Process.Start(startInfo);

            if (process == null)
            {
                _logger.LogWarning("FFmpeg process could not be started.");
                return false;
            }

            Task<string> errorTask = process.StandardError.ReadToEndAsync();
            Task<string> outputTask = process.StandardOutput.ReadToEndAsync();

            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await process.WaitForExitAsync(timeout.Token);

            string error = await errorTask;
            _ = await outputTask;

            if (process.ExitCode != 0 || !File.Exists(finalPath))
            {
                _logger.LogWarning(
                    "FFmpeg browser conversion failed with exit code {ExitCode}: {Error}",
                    process.ExitCode,
                    error);
                return false;
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("FFmpeg browser conversion timed out for {Source}.", sourcePath);
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "FFmpeg is unavailable. Install it or set CAMPUSGUARD_FFMPEG_PATH to ffmpeg.exe.");
            return false;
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
