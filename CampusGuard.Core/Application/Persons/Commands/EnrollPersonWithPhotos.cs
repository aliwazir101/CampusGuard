using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Persons.Commands;

public record UploadedPhoto(string FileName, byte[] Content);

/// <summary>
/// Dashboard photo-upload enrollment: creates a person (or adds photos
/// to an existing one) from browser-uploaded images instead of a camera
/// snapshot. Photos land in the worker's Enroll folder, whose live
/// watcher reloads the gallery within seconds - no restart.
/// </summary>
public record EnrollPersonWithPhotosCommand(
    string Name,
    string RegistrationNo,
    string PersonType,       // Student, Faculty, Employee, Visitor
    string Category,         // Normal, VIP, Blacklist
    IReadOnlyList<UploadedPhoto> Photos,
    string DestinationEnrollPath,
    string? CreatedByUsername = null
) : IRequest<bool>;

public class EnrollPersonWithPhotosCommandHandler : IRequestHandler<EnrollPersonWithPhotosCommand, bool>
{
    private const int MaxPhotoBytes = 10 * 1024 * 1024;
    private static readonly string[] AllowedExtensions = { ".jpg", ".jpeg", ".png", ".bmp" };

    private readonly IFaceDatabase _database;

    public EnrollPersonWithPhotosCommandHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<bool> Handle(EnrollPersonWithPhotosCommand request, CancellationToken cancellationToken)
    {
        string name = request.Name?.Trim() ?? "";
        string regNo = request.RegistrationNo?.Trim() ?? "";
        string category = string.IsNullOrWhiteSpace(request.Category) ? "Normal" : request.Category.Trim();
        string personType = string.IsNullOrWhiteSpace(request.PersonType) ? "Student" : request.PersonType.Trim();

        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Name is required.", nameof(request.Name));

        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Name contains characters that are not allowed.", nameof(request.Name));

        if (string.IsNullOrWhiteSpace(regNo))
            throw new ArgumentException("Registration number is required.", nameof(request.RegistrationNo));

        if (request.Photos == null || request.Photos.Count == 0)
            throw new ArgumentException("At least one photo is required.", nameof(request.Photos));

        foreach (var photo in request.Photos)
        {
            string ext = Path.GetExtension(photo.FileName ?? "").ToLowerInvariant();
            if (!AllowedExtensions.Contains(ext))
                throw new ArgumentException($"'{photo.FileName}' is not a supported image (jpg/jpeg/png/bmp).");
            if (photo.Content == null || photo.Content.Length == 0)
                throw new ArgumentException($"'{photo.FileName}' is empty.");
            if (photo.Content.Length > MaxPhotoBytes)
                throw new ArgumentException($"'{photo.FileName}' is larger than 10 MB.");
        }

        var existing = _database.GetPersons()
            .FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        User? creator = string.IsNullOrEmpty(request.CreatedByUsername)
            ? null
            : _database.GetUserByUsername(request.CreatedByUsername);

        string targetDir;

        if (existing != null)
        {
            if (!existing.RegistrationNo.Equals(regNo, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"'{name}' is already enrolled with registration number " +
                    $"'{existing.RegistrationNo}' - use that number to add photos.");
            }

            // A sub control room may only extend the gallery of persons
            // inside its own scope; anything wider is an Admin job.
            if (creator is { Role: "Operator" } &&
                !_database.GetUserPersons(creator.Id).Contains(existing.Id))
            {
                throw new ArgumentException(
                    "This person is outside your control room's scope - " +
                    "an administrator can add the photos or assign the person to you.");
            }

            // Reuse the person's existing enroll folder whatever its
            // category suffix; only fall back to the requested category
            // when no folder exists yet (photos-only person mismatch).
            targetDir = FindExistingFolder(request.DestinationEnrollPath, name)
                        ?? Path.Combine(request.DestinationEnrollPath, FolderNameFor(name, category));
        }
        else
        {
            var regClash = _database.GetPersons().FirstOrDefault(p =>
                p.RegistrationNo.Equals(regNo, StringComparison.OrdinalIgnoreCase));

            if (regClash != null)
            {
                throw new ArgumentException(
                    $"Registration number '{regNo}' already belongs to {regClash.Name}.",
                    nameof(request.RegistrationNo));
            }

            targetDir = Path.Combine(request.DestinationEnrollPath, FolderNameFor(name, category));

            int personId = _database.SavePerson(new Person
            {
                Name = name,
                RegistrationNo = regNo,
                PersonType = personType,
                Status = "Active",
                ValidFrom = DateTime.UtcNow,
                ValidTo = DateTime.UtcNow.AddYears(4)
            });

            // Same rule as camera enrollment: only a NEWLY created person
            // auto-assigns to the creating Operator's scope.
            if (creator is { Role: "Operator" } && personId > 0)
                _database.AddUserPerson(creator.Id, personId);
        }

        Directory.CreateDirectory(request.DestinationEnrollPath);
        Directory.CreateDirectory(targetDir);

        // Continue the worker's naming convention ({name}_{index}.ext),
        // starting after whatever is already in the folder.
        int index = Directory.GetFiles(targetDir).Length;

        foreach (var photo in request.Photos)
        {
            string ext = Path.GetExtension(photo.FileName ?? ".jpg").ToLowerInvariant();
            string file = Path.Combine(targetDir, $"{name}_{index}{ext}");
            File.WriteAllBytes(file, photo.Content);
            index++;
        }

        _database.SaveAuditEntry(new AuditEntry
        {
            Username = request.CreatedByUsername ?? "system",
            Action = existing == null ? "PersonEnrolled" : "PhotosAdded",
            Target = name,
            Details = $"category={category}, {request.Photos.Count} photo(s) uploaded"
        });

        return Task.FromResult(true);
    }

    private static string FolderNameFor(string name, string category)
    {
        if (category.Equals("VIP", StringComparison.OrdinalIgnoreCase))
            return name + " [VIP]";
        if (category.Equals("Blacklist", StringComparison.OrdinalIgnoreCase))
            return name + " [BLACKLIST]";
        return name;
    }

    private static string? FindExistingFolder(string enrollRoot, string name)
    {
        foreach (var candidate in new[] { name, $"{name} [VIP]", $"{name} [BLACKLIST]" })
        {
            string dir = Path.Combine(enrollRoot, candidate);
            if (Directory.Exists(dir))
                return dir;
        }
        return null;
    }
}
