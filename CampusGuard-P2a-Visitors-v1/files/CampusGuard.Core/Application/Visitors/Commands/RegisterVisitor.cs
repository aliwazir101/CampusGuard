using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Visitors.Queries;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Visitors.Commands;

public record RegisterVisitorCommand(
    string Name,
    string Cnic,
    string Phone,
    string Organization,
    string Purpose,
    string HostName,
    string HostDepartment,
    string Destination,
    string Gate,
    int ValidHours,
    bool CheckInNow,
    DateTime? ExpectedAtLocal,
    string? PerformedBy = null
) : IRequest<VisitorDto>;

public class RegisterVisitorCommandHandler : IRequestHandler<RegisterVisitorCommand, VisitorDto>
{
    private readonly IFaceDatabase _database;

    public RegisterVisitorCommandHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<VisitorDto> Handle(RegisterVisitorCommand request, CancellationToken cancellationToken)
    {
        string name = (request.Name ?? "").Trim();
        string cnic = (request.Cnic ?? "").Trim();

        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Visitor name is required.");
        if (string.IsNullOrWhiteSpace(cnic))
            throw new ArgumentException("CNIC / passport number is required.");
        if (string.IsNullOrWhiteSpace(request.HostName))
            throw new ArgumentException("Host employee is required.");
        if (request.ValidHours < 1 || request.ValidHours > 12)
            throw new ArgumentException("Pass validity must be between 1 and 12 hours.");
        if (!request.CheckInNow && !request.ExpectedAtLocal.HasValue)
            throw new ArgumentException("Expected arrival time is required for a pre-registration.");

        var existing = _database.GetVisitors().ToList();

        // One live pass per person: block a second ACTIVE record for the
        // same CNIC (checked-out history is fine).
        var active = existing.FirstOrDefault(v =>
            v.Status != VisitorWorkflow.CheckedOut &&
            string.Equals(v.Cnic.Trim(), cnic, StringComparison.OrdinalIgnoreCase));
        if (active != null)
            throw new ArgumentException(
                $"An active pass for CNIC '{cnic}' already exists " +
                $"({active.PassId}, {active.Status}). Check that visitor out first.");

        // Unique, human-readable pass id.
        var taken = existing.Select(v => v.PassId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        string passId = "";
        for (int attempt = 0; attempt < 25 && passId.Length == 0; attempt++)
        {
            string candidate = VisitorWorkflow.BuildPassId(
                DateTime.Now, Random.Shared.Next(1000, 10000));
            if (!taken.Contains(candidate)) passId = candidate;
        }
        if (passId.Length == 0)
            passId = $"VIS-{DateTime.Now:yyMMddHHmmss}";

        var nowUtc = DateTime.UtcNow;
        var visitor = new Visitor
        {
            PassId = passId,
            Name = name,
            Cnic = cnic,
            Phone = (request.Phone ?? "").Trim(),
            Organization = string.IsNullOrWhiteSpace(request.Organization)
                ? "Independent Visitor"
                : request.Organization.Trim(),
            Purpose = (request.Purpose ?? "").Trim(),
            HostName = request.HostName.Trim(),
            HostDepartment = (request.HostDepartment ?? "").Trim(),
            Destination = (request.Destination ?? "").Trim(),
            Gate = (request.Gate ?? "").Trim(),
            ValidHours = request.ValidHours,
            CreatedUtc = nowUtc
        };

        if (request.CheckInNow)
        {
            visitor.Status = VisitorWorkflow.CheckedIn;
            visitor.CheckInUtc = nowUtc;
            visitor.ValidUntilUtc = nowUtc.AddHours(request.ValidHours);
        }
        else
        {
            visitor.Status = VisitorWorkflow.Expected;
            visitor.ExpectedAtUtc = request.ExpectedAtLocal!.Value.ToUniversalTime();
        }

        int id = _database.SaveVisitor(visitor);
        if (id <= 0)
            throw new InvalidOperationException(
                "The database is unavailable - the visitor was NOT saved.");
        visitor.Id = id;

        _database.SaveAuditEntry(new AuditEntry
        {
            Username = request.PerformedBy ?? "system",
            Action = "VisitorRegistered",
            Target = passId,
            Details = $"name={name}, host={visitor.HostName}, gate={visitor.Gate}, " +
                      $"status={visitor.Status}, validHours={visitor.ValidHours}"
        });

        return Task.FromResult(new VisitorDto(
            visitor.Id, visitor.PassId, visitor.Name, visitor.Cnic, visitor.Phone,
            visitor.Organization, visitor.Purpose, visitor.HostName, visitor.HostDepartment,
            visitor.Destination, visitor.Gate, visitor.Status, visitor.ValidHours,
            visitor.ExpectedAtUtc?.ToLocalTime(), visitor.CheckInUtc?.ToLocalTime(),
            visitor.CheckOutUtc?.ToLocalTime(), visitor.ValidUntilUtc?.ToLocalTime(),
            visitor.CreatedUtc.ToLocalTime()));
    }
}
