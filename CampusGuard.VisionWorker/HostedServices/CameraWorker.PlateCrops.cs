using CampusGuard.Core.Application.Evidence;
using CampusGuard.Infrastructure.AI.Anpr;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace CampusGuard.VisionWorker.HostedServices;

public partial class CameraWorker
{
    private readonly Func<string, Mat, bool> _writePlateImage = (path, image) => Cv2.ImWrite(path, image);

    // Filename length does not depend on camera/plate text. Crop identifies this
    // observation's selected candidate, not proof that OCR/consensus is correct.
    private string? SavePlateCrop(Mat frame, PlateResult plate, string cameraName, DateTime utc, string? acceptedText = null)
    {
        try
        {
            int marginX = plate.Box.Width / 10, marginY = plate.Box.Height / 10;
            int x = Math.Max(plate.Box.X - marginX, 0), y = Math.Max(plate.Box.Y - marginY, 0);
            int right = Math.Min(plate.Box.X + plate.Box.Width + marginX, frame.Width);
            int bottom = Math.Min(plate.Box.Y + plate.Box.Height + marginY, frame.Height);
            if (right <= x || bottom <= y) return null;
            using var crop = new Mat(frame, new Rect(x, y, right - x, bottom - y)).Clone();
            string name = $"plate_{utc:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}.jpg";
            if (!TryWritePlateCrop(crop, name)) return null;
            _logger.LogInformation("Plate crop saved: {File}", name);
            return name;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Plate evidence unavailable ({FailureType}).", ex.GetType().Name);
            return null;
        }
    }

    private bool TryWritePlateCrop(Mat image, string name)
    {
        if (!PlateCropFiles.IsSupported(name)) return false;
        string? staged = null;
        bool ownsStaged = false;
        try
        {
            Directory.CreateDirectory(_plateCropDir);
            staged = Path.Combine(_plateCropDir, $".plate-{Guid.NewGuid():N}.jpg");
            using (var reservation = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                ownsStaged = true;
            if (!_writePlateImage(staged, image)) throw new IOException("Image writer returned false.");
            var file = new FileInfo(staged);
            if (!file.Exists || file.Length == 0) throw new IOException("Image output unavailable.");
            using (var bytes = File.OpenRead(staged))
            {
                if (bytes.Length < 4 || bytes.ReadByte() != 0xff || bytes.ReadByte() != 0xd8)
                    throw new IOException("Image is not a complete JPEG.");
                bytes.Seek(-2, SeekOrigin.End);
                if (bytes.ReadByte() != 0xff || bytes.ReadByte() != 0xd9)
                    throw new IOException("Image is not a complete JPEG.");
            }
            using (var check = Cv2.ImRead(staged))
                if (check.Empty() || check.Width != image.Width || check.Height != image.Height)
                    throw new IOException("Image output invalid.");
            // Same-directory rename, no overwrite, no timestamp/name inference.
            File.Move(staged, Path.Combine(_plateCropDir, name), overwrite: false);
            ownsStaged = false;
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Plate evidence unavailable ({FailureType}).", ex.GetType().Name);
            return false;
        }
        finally
        {
            if (ownsStaged && staged != null)
            {
                try { File.Delete(staged); }
                catch (Exception ex) { _logger.LogWarning("Unpublished plate staging cleanup failed ({FailureType}).", ex.GetType().Name); }
            }
        }
    }
}
