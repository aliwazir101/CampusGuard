using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Persons.Commands;

[RequiresRole(AccessControl.Operator)]
public record EnrollPersonCommand(
    string Name,
    string RegistrationNo,
    string Category,
    string SourceSnapshotPath,
    string DestinationEnrollPath,
    string? CreatedByUsername = null
) : IRequest<bool>, IAuthorizedRequest, IScopedRequest
{
    // SEC-1 3b (D13): control-room scope, enforced by AuthorizationBehavior.
    public bool IsInScope(RequestScope scope) =>
        scope.EvidenceFile(SourceSnapshotPath);
}

/// <summary>
/// Converts an unknown-face snapshot into a stable PersonId enrollment.
/// RegistrationNo is the human/business key; every folder and later match is
/// linked by the database PersonId, never by a display-name string.
/// </summary>
public class EnrollPersonCommandHandler : IRequestHandler<EnrollPersonCommand, bool>
{
    private readonly IFaceDatabase _database;

    public EnrollPersonCommandHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<bool> Handle(EnrollPersonCommand request, CancellationToken cancellationToken)
    {
        string name = request.Name?.Trim() ?? string.Empty;
        string regNo = request.RegistrationNo?.Trim() ?? string.Empty;
        string category = string.IsNullOrWhiteSpace(request.Category)
            ? "Normal"
            : request.Category.Trim();

        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Name is required.", nameof(request.Name));

        if (string.IsNullOrWhiteSpace(regNo))
            throw new ArgumentException(
                "Registration number is required.", nameof(request.RegistrationNo));

        if (!File.Exists(request.SourceSnapshotPath))
            throw new FileNotFoundException(
                "Source snapshot file not found.", request.SourceSnapshotPath);

        var persons = _database.GetPersons().ToList();
        var existing = persons.FirstOrDefault(p =>
            p.RegistrationNo.Equals(regNo, StringComparison.OrdinalIgnoreCase));

        int personId;
        string authoritativeName;
        bool created;

        if (existing != null)
        {
            if (!existing.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"Registration number '{regNo}' belongs to '{existing.Name}', " +
                    $"not '{name}'. Open that person record to enroll this snapshot.",
                    nameof(request.RegistrationNo));
            }

            personId = existing.Id;
            authoritativeName = existing.Name;
            created = false;
        }
        else
        {
            string personType = category.Equals("VIP", StringComparison.OrdinalIgnoreCase)
                ? "Faculty"
                : category.Equals("Blacklist", StringComparison.OrdinalIgnoreCase)
                    ? "Visitor"
                    : "Student";

            personId = _database.SavePerson(new Person
            {
                Name = name,
                RegistrationNo = regNo,
                PersonType = personType,
                Status = "Active",
                ValidFrom = DateTime.UtcNow,
                ValidTo = DateTime.UtcNow.AddYears(4)
            });

            if (personId <= 0)
                throw new InvalidOperationException("The person record could not be created.");

            authoritativeName = name;
            created = true;

            if (!string.IsNullOrEmpty(request.CreatedByUsername))
            {
                var creator = _database.GetUserByUsername(request.CreatedByUsername);
                if (creator is { Role: "Operator" })
                    _database.AddUserPerson(creator.Id, personId);
            }
        }

        string targetDir = EnrollmentFolderIdentity.ResolveDirectoryForWrite(
            request.DestinationEnrollPath,
            personId,
            authoritativeName,
            category);

        int index = Directory.GetFiles(targetDir).Length;
        string targetFile = Path.Combine(targetDir, $"person_{personId}_{index}.jpg");
        File.Copy(request.SourceSnapshotPath, targetFile, overwrite: false);

        _database.SaveAuditEntry(new AuditEntry
        {
            Username = request.CreatedByUsername ?? "system",
            Action = created ? "PersonEnrolled" : "PhotosAdded",
            Target = $"PersonId {personId}: {authoritativeName}",
            Details = $"registration={regNo}, category={category}, from unknown snapshot"
        });

        return Task.FromResult(true);
    }
}
