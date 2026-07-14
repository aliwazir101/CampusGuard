using CampusGuard.Core.Application.Common;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Persons.Commands;

public record EnrollPersonCommand(
    string Name,
    string RegistrationNo,
    string Category, // "Normal", "VIP", "Blacklist"
    string SourceSnapshotPath, // absolute path of source jpg in unknown/ folder
    string DestinationEnrollPath, // absolute path of the root Enroll/ folder
    string? CreatedByUsername = null // Operator enrollments auto-assign to their sub control room
) : IRequest<bool>;

public class EnrollPersonCommandHandler : IRequestHandler<EnrollPersonCommand, bool>
{
    private readonly IFaceDatabase _database;

    public EnrollPersonCommandHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<bool> Handle(EnrollPersonCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            throw new ArgumentException("Name is required.", nameof(request.Name));

        if (string.IsNullOrWhiteSpace(request.RegistrationNo))
            throw new ArgumentException("Registration number is required.", nameof(request.RegistrationNo));

        if (!File.Exists(request.SourceSnapshotPath))
            throw new FileNotFoundException("Source snapshot file not found.", request.SourceSnapshotPath);

        // Normalize inputs
        string name = request.Name.Trim();
        string regNo = request.RegistrationNo.Trim();
        string category = request.Category?.Trim() ?? "Normal";

        // RegistrationNo is UNIQUE in the database - fail fast with a
        // clear message instead of a constraint exception AFTER the
        // photo has already been copied into the Enroll folder.
        var regClash = _database.GetPersons().FirstOrDefault(p =>
            p.RegistrationNo.Equals(regNo, StringComparison.OrdinalIgnoreCase) &&
            !p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        if (regClash != null)
        {
            throw new ArgumentException(
                $"Registration number '{regNo}' already belongs to {regClash.Name}.",
                nameof(request.RegistrationNo));
        }

        // Determine destination folder name based on category suffix
        string folderName = name;
        if (category.Equals("VIP", StringComparison.OrdinalIgnoreCase))
        {
            folderName += " [VIP]";
        }
        else if (category.Equals("Blacklist", StringComparison.OrdinalIgnoreCase))
        {
            folderName += " [BLACKLIST]";
        }

        string targetDir = Path.Combine(request.DestinationEnrollPath, folderName);
        
        // Ensure parent directory exists
        Directory.CreateDirectory(request.DestinationEnrollPath);
        Directory.CreateDirectory(targetDir);

        // Copy source snapshot to enrollment target file (as first image index 0)
        string targetFile = Path.Combine(targetDir, $"{name}_0.jpg");
        File.Copy(request.SourceSnapshotPath, targetFile, overwrite: true);

        // Pre-insert Person into DB to ensure immediate consistency
        var existing = _database.GetPersons()
            .FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        if (existing == null)
        {
            string personType = "Student";
            if (category.Equals("VIP", StringComparison.OrdinalIgnoreCase))
                personType = "Faculty";
            else if (category.Equals("Blacklist", StringComparison.OrdinalIgnoreCase))
                personType = "Visitor";

            int personId = _database.SavePerson(new Person
            {
                Name = name,
                RegistrationNo = regNo,
                PersonType = personType,
                Status = "Active",
                ValidFrom = DateTime.UtcNow,
                ValidTo = DateTime.UtcNow.AddYears(4)
            });

            // A sub control room (Operator) that CREATES a person gets
            // them in its own scope automatically - otherwise the person
            // they just enrolled would be invisible to them. Deliberately
            // limited to NEWLY created persons: granting scope on
            // re-enrollment of an existing person would let an Operator
            // pull any known person (e.g. a VIP) into their own scope
            // just by typing that person's name.
            if (!string.IsNullOrEmpty(request.CreatedByUsername) && personId > 0)
            {
                var creator = _database.GetUserByUsername(request.CreatedByUsername);
                if (creator is { Role: "Operator" })
                    _database.AddUserPerson(creator.Id, personId);
            }
        }

        _database.SaveAuditEntry(new AuditEntry
        {
            Username = request.CreatedByUsername ?? "system",
            Action = existing == null ? "PersonEnrolled" : "PhotosAdded",
            Target = name,
            Details = $"category={category}, from unknown snapshot"
        });

        return Task.FromResult(true);
    }
}
