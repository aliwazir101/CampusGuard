using CampusGuard.Core.Application.Persons;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.AI;
using CampusGuard.Infrastructure.Hardware;
using CampusGuard.VisionWorker.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenCvSharp;

namespace CampusGuard.VisionWorker.Enrollment;

/// <summary>
/// Live camera enrollment into a stable PersonId folder. Usage:
///   --enroll "registration number or unique name"
///   --enroll-id 42
/// The database person is resolved before any photo is written; display names
/// never become identity keys.
/// </summary>
public class EnrollmentCapture
{
    private readonly ILogger<EnrollmentCapture> _logger;
    private readonly IServiceProvider _services;
    private readonly IFaceDatabase _database;
    private readonly CameraSettings _settings;
    private readonly MultiCameraSettings _multi;
    private readonly RecognitionSettings _recognition;

    public EnrollmentCapture(
        ILogger<EnrollmentCapture> logger,
        IServiceProvider services,
        IFaceDatabase database,
        IOptions<CameraSettings> options,
        IOptions<MultiCameraSettings> multiOptions,
        IOptions<RecognitionSettings> recognitionOptions)
    {
        _logger = logger;
        _services = services;
        _database = database;
        _settings = options.Value;
        _multi = multiOptions.Value;
        _recognition = recognitionOptions.Value;
    }

    public int Run(string personReference, int? explicitPersonId = null)
    {
        Person? person = ResolvePerson(personReference, explicitPersonId);
        if (person == null)
            return 1;

        var cam = ResolveCamera();
        if (cam == null)
        {
            _logger.LogError("No enabled camera in configuration.");
            return 1;
        }

        string root = Path.IsPathRooted(_recognition.EnrollPath)
            ? _recognition.EnrollPath
            : Path.Combine(AppContext.BaseDirectory, _recognition.EnrollPath);

        string category = ResolveCategory(person.Id);
        string dir;

        try
        {
            dir = EnrollmentFolderIdentity.ResolveDirectoryForWrite(
                root, person.Id, person.Name, category);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Could not resolve enrollment folder for PersonId {PersonId}.", person.Id);
            return 1;
        }

        int target = Math.Max(_recognition.EnrollCaptureCount, 1);
        string window = $"Enrollment - {person.Name} (PersonId {person.Id})";

        OpenCvCameraAdapter? camera = null;
        IFaceDetector? detector = null;

        try
        {
            camera = new OpenCvCameraAdapter(cam.Name, cam.Name)
            {
                HttpSourceIsLive = _settings.LiveHttpSources.Contains(cam.Source, StringComparer.Ordinal)
            };
            detector = _services.GetRequiredService<IFaceDetector>();

            _logger.LogInformation(
                "Enrolling PersonId {PersonId} ({Person}) on camera {Camera}. " +
                "Look at the camera and vary your angle slightly. ESC cancels.",
                person.Id, person.Name, cam.Name);

            try
            {
                camera.ConnectAsync(cam.Source).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    "[{Camera}] Could not connect (source {Source}): {Error}",
                    cam.Name,
                    CampusGuard.Core.Domain.Common.CameraSourceUrl.Redact(cam.Source),
                    CampusGuard.Core.Domain.Common.CameraSourceUrl.Redact(ex.Message));
                return 1;
            }

            int captured = 0;
            int fileIndex = Directory.GetFiles(dir).Length;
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
                        face.Score >= FaceDetectionThreshold.From(_recognition.MinDetectionScore).Value;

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
                            dir, $"person_{person.Id}_{fileIndex++}_{now:yyyyMMdd_HHmmss_fff}.jpg");

                        SaveCrop(frame, face.Box, file);
                        captured++;
                        lastCaptureUtc = now;

                        _logger.LogInformation(
                            "Captured {Done}/{Target} for PersonId {PersonId}: {File}",
                            captured, target, person.Id, file);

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

                if (Cv2.WaitKey(30) == 27)
                {
                    _logger.LogWarning("Enrollment cancelled.");
                    return 1;
                }
            }

            _logger.LogInformation(
                "Enrollment complete for PersonId {PersonId}: {Count} photo(s) in {Dir}.",
                person.Id, captured, dir);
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
                // Window may not exist.
            }
        }
    }

    private Person? ResolvePerson(string reference, int? explicitPersonId)
    {
        var persons = _database.GetPersons().ToList();

        if (explicitPersonId.HasValue)
        {
            var byId = _database.GetPersonById(explicitPersonId.Value);
            if (byId == null)
                _logger.LogError("PersonId {PersonId} does not exist.", explicitPersonId.Value);
            return byId;
        }

        reference = reference?.Trim() ?? string.Empty;
        if (reference.Length == 0)
        {
            _logger.LogError("Person reference is empty.");
            return null;
        }

        var byRegistration = persons.FirstOrDefault(p =>
            p.RegistrationNo.Equals(reference, StringComparison.OrdinalIgnoreCase));
        if (byRegistration != null)
            return byRegistration;

        var byName = persons.Where(p =>
            p.Name.Equals(reference, StringComparison.OrdinalIgnoreCase)).ToList();

        if (byName.Count == 1)
            return byName[0];

        if (byName.Count > 1)
        {
            _logger.LogError(
                "More than one person is named '{Name}'. Use --enroll-id <PersonId> " +
                "or pass the registration number.", reference);
            return null;
        }

        try
        {
            int id = _database.SavePerson(new Person
            {
                Name = reference,
                RegistrationNo = reference,
                PersonType = "Student",
                Status = "Active"
            });

            _logger.LogWarning(
                "No existing person matched '{Reference}'. Created PersonId {PersonId} " +
                "for backward compatibility. Dashboard enrollment with a real " +
                "registration number is recommended.", reference, id);

            return id > 0 ? _database.GetPersonById(id) : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not create person '{Reference}'.", reference);
            return null;
        }
    }

    private string ResolveCategory(int personId)
    {
        foreach (var watchlist in _database.GetWatchlists())
        {
            if (!_database.GetWatchlistEntries(watchlist.Id)
                    .Any(entry => entry.PersonId == personId))
            {
                continue;
            }

            if (watchlist.Name.Equals("Blacklist", StringComparison.OrdinalIgnoreCase))
                return PersonCategory.Blacklist;

            if (watchlist.Name.Equals("VIP", StringComparison.OrdinalIgnoreCase))
                return PersonCategory.Vip;
        }

        return PersonCategory.Normal;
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
