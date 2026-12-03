using System;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using CampusGuard.Core.Domain.Hardware;
using OpenCvSharp;

namespace CampusGuard.Infrastructure.Hardware;

public class RtspValidator : IRtspValidator
{
    public async Task<RtspValidationResult> ValidateStreamAsync(string sourceUrl)
    {
        if (string.IsNullOrWhiteSpace(sourceUrl))
            return new RtspValidationResult(false, "Source URL is empty.");

        return await Task.Run(() =>
        {
            string sourceId = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(sourceUrl)));
            using var adapter = new OpenCvCameraAdapter($"validation:{sourceId}", "Validation Adapter");
            try
            {
                // NOTE on timeouts: the old Wait(5s) pattern was theater -
                // ConnectAsync runs synchronously, so Wait() always returned
                // after the fact and an unreachable host hung for a minute.
                // Native open/read timing depends on the backend and option
                // acceptance. Neither a configured option nor Task.Run proves
                // cancellation or a fixed completion deadline.
                adapter.ConnectAsync(sourceUrl).GetAwaiter().GetResult();

                if (!adapter.IsConnected)
                    return new RtspValidationResult(false,
                        "Connection failed (host unreachable or invalid RTSP port).");

                // The first read after an RTSP open is often empty while the
                // decoder waits for a keyframe - give it a few attempts.
                byte[]? frame = null;
                for (int attempt = 0; attempt < 5 && (frame == null || frame.Length == 0); attempt++)
                {
                    frame = adapter.CaptureFrameAsync().GetAwaiter().GetResult();
                    if (frame == null || frame.Length == 0)
                        System.Threading.Thread.Sleep(400);
                }

                if (frame == null || frame.Length == 0)
                    return new RtspValidationResult(false,
                        "Stream opened but no frame received (wrong sub-stream path, or the camera limits concurrent viewers).");

                int width = 0, height = 0;
                try
                {
                    using var mat = Cv2.ImDecode(frame, ImreadModes.Color);
                    width = mat.Width;
                    height = mat.Height;
                }
                catch (Exception ex)
                {
                    return new RtspValidationResult(false, $"Failed to decode frame: {ex.Message}");
                }

                // Codec is not claimed anymore: the old code hardcoded
                // "H264" without checking (fabricated data). Resolution is
                // what we actually measured, so that is what we report.
                return new RtspValidationResult(true, "Connected", width, height, "");
            }
            catch (AggregateException aggEx)
            {
                return ParseException(aggEx.GetBaseException());
            }
            catch (Exception ex)
            {
                return ParseException(ex);
            }
        });
    }

    private static RtspValidationResult ParseException(Exception ex)
    {
        string msg =
            SanitizeCredentialText(
                ex.Message);

        if (msg.Contains("401") || msg.Contains("Unauthorized"))
            return new RtspValidationResult(false, "Authentication failed (invalid credentials)");
        if (msg.Contains("404") || msg.Contains("Not Found"))
            return new RtspValidationResult(false, "RTSP path not found (404)");
        if (msg.Contains("timeout", StringComparison.OrdinalIgnoreCase))
            return new RtspValidationResult(false, "Connection timeout");
        if (msg.Contains("refused") || msg.Contains("unreachable"))
            return new RtspValidationResult(false, "Host unreachable / connection refused");

        return new RtspValidationResult(false, $"Unable to negotiate stream: {msg}");
    }

    private static string SanitizeCredentialText(
        string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return
                "Unknown stream error";
        }

        return
            Regex.Replace(
                message,
                @"(?i)\b(rtsp|https?)://[^/\s@]+@",
                "$1://***:***@");
    }
}
