using CampusGuard.Core.Domain.AI;
using CampusGuard.Infrastructure.Hardware;
using CampusGuard.VisionWorker.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenCvSharp;

namespace CampusGuard.VisionWorker.Enrollment;

/// <summary>
/// Live enrollment: captures face photos from the camera straight into
/// the Enroll folder, so enrollment happens in the SAME domain (camera,
/// lighting, resolution) as recognition. The camera comes from
/// configuration (first enabled MultiCamera entry, falling back to the
/// legacy CameraSettings section) - nothing hardcoded. Usage:
///   dotnet run --project CampusGuard.VisionWorker -- --enroll "Person Name"
/// </summary>
public class EnrollmentCapture
{
    private readonly ILogger<EnrollmentCapture> _logger;
    private readonly IServiceProvider _services;
    private readonly CameraSettings _settings;
    private readonly MultiCameraSettings _multi;
    private readonly RecognitionSettings _recognition;

    public EnrollmentCapture(
        ILogger<EnrollmentCapture> logger,
        IServiceProvider services,
        IOptions<CameraSettings> options,
        IOptions<MultiCameraSettings> multiOptions,
        IOptions<RecognitionSettings> recognitionOptions)
    {
        _logger = logger;
        _services = services;
        _settings = options.Value;
        _multi = multiOptions.Value;
        _recognition = recognitionOptions.Value;
    }

    public int Run(string personName)
    {
        personName = personName.Trim();

        if (personName.Length == 0)
        {
            _logger.LogError("Person name is empty.");
            return 1;
        }

        var cam = ResolveCamera();

        if (cam == null)
        {
            _logger.LogError("No enabled camera in configuration.");
            return 1;
        }

        string root = Path.IsPathRooted(_recognition.EnrollPath)
            ? _recognition.EnrollPath
            : Path.Combine(AppContext.BaseDirectory, _recognition.EnrollPath);

        string dir = Path.Combine(root, personName);
        Directory.CreateDirectory(dir);

        int target = Math.Max(_recognition.EnrollCaptureCount, 1);
        string window = "Enrollment - " + personName;

        OpenCvCameraAdapter? camera = null;
        IFaceDetector? detector = null;

        try
        {
            camera = new OpenCvCameraAdapter(cam.Name, cam.Name);
            detector = _services.GetRequiredService<IFaceDetector>();

            _logger.LogInformation(
                "Enrolling {Person} on camera {Camera}. Look at the camera " +
                "and vary your angle slightly between captures. ESC cancels.",
                personName, cam.Name);

            try
            {
                camera.ConnectAsync(cam.Source).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    "[{Camera}] Could not connect (source {Source}): {Error}",
                    cam.Name, cam.Source, ex.Message);
                return 1;
            }

            int captured = 0;
            var lastCaptureUtc = DateTime.MinValue;

            while (captured < target)
            {
                byte[]? frameBytes = camera.CaptureFrameAsync().GetAwaiter().GetResult();

                if (frameBytes == null)
                {
                    Thread.Sleep(30);
                    continue;
                }

                using var frame = Cv2.ImDecode(frameBytes, ImreadModes.Color);

                if (frame == null || frame.Empty())
                {
                    Thread.Sleep(30);
                    continue;
                }

                var faces = detector.Detect(frameBytes);
                var now = DateTime.UtcNow;

                string message;
                Scalar color;

                if (faces.Length == 0)
                {
                    message = "No face - come closer";
                    color = Scalar.Yellow;
                }
                else if (faces.Length > 1)
                {
                    message = "One face only please";
                    color = Scalar.Yellow;
                }
                else
                {
                    var face = faces[0];

                    bool quality =
                        Math.Min(face.Box.Width, face.Box.Height) >= _recognition.MinFaceSizePx &&
                        face.Score >= _recognition.MinDetectionScore;

                    if (!quality)
                    {
                        message = "Come closer / hold still";
                        color = Scalar.Yellow;
                    }
                    else if ((now - lastCaptureUtc).TotalMilliseconds < 800)
                    {
                        message = "Hold...";
                        color = Scalar.Lime;
                    }
                    else
                    {
                        string file = Path.Combine(
                            dir, $"capture_{now:yyyyMMdd_HHmmss_fff}.jpg");

                        SaveCrop(frame, face.Box, file);
                        captured++;
                        lastCaptureUtc = now;

                        _logger.LogInformation(
                            "Captured {Done}/{Target}: {File}",
                            captured, target, file);

                        message = "Captured!";
                        color = Scalar.Lime;
                    }

                    var box = new Rect(face.Box.X, face.Box.Y, face.Box.Width, face.Box.Height);
                    Cv2.Rectangle(frame, box, color, 2);
                }

                Cv2.PutText(
                    frame,
                    $"{message}  ({captured}/{target})",
                    new Point(12, 28),
                    HersheyFonts.HersheySimplex,
                    0.7,
                    color,
                    2);

                Cv2.ImShow(window, frame);

                int key = Cv2.WaitKey(30);

                if (key == 27)
                {
                    _logger.LogWarning("Enrollment cancelled.");
                    return 1;
                }
            }

            _logger.LogInformation(
                "Enrollment complete: {Count} photo(s) in {Dir}. A running " +
                "worker reloads its gallery automatically within seconds; " +
                "otherwise it loads at next start.",
                captured, dir);
            return 0;
        }
        finally
        {
            if (camera != null)
            {
                try
                {
                    camera.DisconnectAsync().GetAwaiter().GetResult();
                }
                catch
                {
                    // Best effort.
                }

                camera.Dispose();
            }

            (detector as IDisposable)?.Dispose();

            try
            {
                Cv2.DestroyWindow(window);
            }
            catch
            {
                // The window may not exist - nothing to clean up.
            }
        }
    }

    private CameraConfig? ResolveCamera()
    {
        var fromMulti = _multi.Cameras.FirstOrDefault(c => c.Enabled);

        if (fromMulti != null)
            return fromMulti;

        if (_settings.Enabled)
        {
            return new CameraConfig
            {
                Name = _settings.Name,
                Source = _settings.Source,
                Enabled = true,
                ShowPreview = true
            };
        }

        return null;
    }

    private static void SaveCrop(Mat frame, CampusGuard.Core.Domain.Common.FaceRect box, string file)
    {
        // Face plus 40% margin, clamped to the frame - enough context for
        // YuNet to re-detect it cleanly at gallery load.
        int marginX = (int)(box.Width * 0.4);
        int marginY = (int)(box.Height * 0.4);

        int x = Math.Max(box.X - marginX, 0);
        int y = Math.Max(box.Y - marginY, 0);
        int right = Math.Min(box.X + box.Width + marginX, frame.Width);
        int bottom = Math.Min(box.Y + box.Height + marginY, frame.Height);

        using var crop = new Mat(frame, new Rect(x, y, right - x, bottom - y)).Clone();
        Cv2.ImWrite(file, crop);
    }
}
