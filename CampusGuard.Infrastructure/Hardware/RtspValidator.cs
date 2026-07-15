using System;
using System.Threading.Tasks;
using CampusGuard.Core.Domain.Hardware;
using OpenCvSharp;

namespace CampusGuard.Infrastructure.Hardware;

public class RtspValidator : IRtspValidator
{
    public async Task<RtspValidationResult> ValidateStreamAsync(string sourceUrl)
    {
        if (string.IsNullOrWhiteSpace(sourceUrl))
        {
            return new RtspValidationResult(false, "Source URL is empty.");
        }

        // Perform actual connection test asynchronously on a Task runner thread
        return await Task.Run(() =>
        {
            using var adapter = new OpenCvCameraAdapter("temp_val", "Validation Adapter");
            try
            {
                // Connect via OpenCvCameraAdapter ConnectAsync method
                var connectTask = adapter.ConnectAsync(sourceUrl);
                connectTask.Wait(TimeSpan.FromSeconds(5)); // Timeout connection after 5 seconds

                if (!connectTask.IsCompleted || !adapter.IsConnected)
                {
                    return new RtspValidationResult(false, "Connection timed out (host unreachable or invalid RTSP port).");
                }

                // Attempt to retrieve a frame to verify stream capability
                var captureTask = adapter.CaptureFrameAsync();
                captureTask.Wait(TimeSpan.FromSeconds(3));

                if (!captureTask.IsCompleted)
                {
                    return new RtspValidationResult(false, "Frame capture timed out. Stream did not return any frames.");
                }

                byte[]? frame = captureTask.Result;
                if (frame == null || frame.Length == 0)
                {
                    return new RtspValidationResult(false, "Stream opened successfully but failed to capture first frame.");
                }

                // Retrieve video resolution from captured frame
                int width = 0;
                int height = 0;
                try
                {
                    using var mat = Cv2.ImDecode(frame, ImreadModes.Color);
                    width = mat.Width;
                    height = mat.Height;
                }
                catch (Exception ex)
                {
                    return new RtspValidationResult(false, $"Failed to decode stream frame: {ex.Message}");
                }

                return new RtspValidationResult(true, "Connected", width, height, "H264");
            }
            catch (AggregateException aggEx)
            {
                var baseEx = aggEx.GetBaseException();
                return ParseException(baseEx);
            }
            catch (Exception ex)
            {
                return ParseException(ex);
            }
        });
    }

    private static RtspValidationResult ParseException(Exception ex)
    {
        string msg = ex.Message;

        if (msg.Contains("401") || msg.Contains("Unauthorized"))
        {
            return new RtspValidationResult(false, "Authentication failed (invalid credentials)");
        }
        if (msg.Contains("404") || msg.Contains("Not Found"))
        {
            return new RtspValidationResult(false, "RTSP path not found (404)");
        }
        if (msg.Contains("timeout") || msg.Contains("Timeout"))
        {
            return new RtspValidationResult(false, "Connection timeout");
        }
        if (msg.Contains("refused") || msg.Contains("unreachable"))
        {
            return new RtspValidationResult(false, "Host unreachable / connection refused");
        }

        return new RtspValidationResult(false, $"Unable to negotiate stream: {ex.Message}");
    }
}
