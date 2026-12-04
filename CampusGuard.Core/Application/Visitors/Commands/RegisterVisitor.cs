using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Visitors.Queries;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Visitors.Commands;

[RequiresRole(AccessControl.Operator)]
public record RegisterVisitorCommand(
    string Name,
    string Cnic,
    string Phone,
    string Organization,
    string Purpose,
    int HostPersonId,
    string HostDepartment,
    string Destination,
    string AllowedArea,
    string Gate,
    int ValidHours,
    string PassType,
    string? RequestedPassCode,
    bool CheckInNow,
    DateTime? ExpectedAtLocal,
    string? PerformedBy = null
) : IRequest<VisitorDto>, IAuthorizedRequest, IScopedRequest
{
    // SEC-1 3b (D13): control-room scope, enforced by AuthorizationBehavior.
    public bool IsInScope(RequestScope scope) =>
        scope.Person(HostPersonId);
}

public class RegisterVisitorCommandHandler : IRequestHandler<RegisterVisitorCommand, VisitorDto>
{
    private readonly IFaceDatabase _database;

    public RegisterVisitorCommandHandler(IFaceDatabase database) => _database = database;

    public Task<VisitorDto> Handle(RegisterVisitorCommand request, CancellationToken cancellationToken)
    {
        string name = (request.Name ?? string.Empty).Trim();
        string cnic = (request.Cnic ?? string.Empty).Trim();
        string actor = string.IsNullOrWhiteSpace(request.PerformedBy) ? "system" : request.PerformedBy.Trim();

        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Visitor name is required.");
        if (string.IsNullOrWhiteSpace(cnic))
            throw new ArgumentException("CNIC / passport number is required.");
        if (request.ValidHours is < 1 or > 12)
            throw new ArgumentException("Pass validity must be between 1 and 12 hours.");
        if (!request.CheckInNow && !request.ExpectedAtLocal.HasValue)
            throw new ArgumentException("Expected arrival time is required for a pre-registration.");

        var host = _database.GetPersonById(request.HostPersonId)
            ?? throw new ArgumentException("Select a valid host employee.");
        var nowUtc = DateTime.UtcNow;
        if (host.Status != "Active" || host.ValidFrom > nowUtc || host.ValidTo < nowUtc ||
            (host.PersonType != "Faculty" && host.PersonType != "Employee"))
            throw new ArgumentException("Selected host is not an active employee/faculty member.");

        string passType = NormalizePassType(request.PassType);
        string requestedCode = VisitorWorkflow.NormalizePassCode(request.RequestedPassCode);
        if (passType == "RFID" && string.IsNullOrWhiteSpace(requestedCode))
            throw new ArgumentException("RFID/card token is required for an RFID visitor pass.");
        if (requestedCode.Length > 80)
            throw new ArgumentException("Visitor pass token is too long.");

        var existing = _database.GetVisitors().ToList();
        var active = existing.FirstOrDefault(v =>
            !VisitorWorkflow.IsTerminal(v) &&
            string.Equals(v.Cnic.Trim(), cnic, StringComparison.OrdinalIgnoreCase));
        if (active != null)
            throw new ArgumentException(
                $"An active visitor request for this CNIC already exists ({active.PassId}, {active.Status}).");

        string passId = BuildUniquePassId(existing);
        var visitor = new Visitor
        {
            PassId = passId,
            Name = name,
            Cnic = cnic,
            Phone = (request.Phone ?? string.Empty).Trim(),
            Organization = string.IsNullOrWhiteSpace(request.Organization)
                ? "Independent Visitor"
                : request.Organization.Trim(),
            Purpose = string.IsNullOrWhiteSpace(request.Purpose) ? "Official Visit" : request.Purpose.Trim(),
            HostPersonId = host.Id,
            HostRegistrationNo = host.RegistrationNo,
            HostName = host.Name,
            HostDepartment = (request.HostDepartment ?? string.Empty).Trim(),
            Destination = (request.Destination ?? string.Empty).Trim(),
            AllowedArea = string.IsNullOrWhiteSpace(request.AllowedArea)
                ? (request.Destination ?? string.Empty).Trim()
                : request.AllowedArea.Trim(),
            Gate = (request.Gate ?? string.Empty).Trim(),
            ValidHours = request.ValidHours,
            PassType = passType,
            PassCode = passType == "RFID" ? requestedCode : string.Empty,
            CreatedUtc = nowUtc,
            Version = 1
        };

        if (request.CheckInNow)
        {
            visitor.ApprovalStatus = VisitorWorkflow.ApprovalApproved;
            visitor.ApprovedBy = actor;
            visitor.ApprovedUtc = nowUtc;
            if (string.IsNullOrWhiteSpace(visitor.PassCode))
                visitor.PassCode = VisitorWorkflow.BuildPassCode();
            visitor.PassStatus = VisitorWorkflow.PassActive;
            visitor.Status = VisitorWorkflow.CheckedIn;
            visitor.ValidFromUtc = nowUtc;
            visitor.ValidUntilUtc = nowUtc.AddHours(request.ValidHours);
            visitor.CheckInUtc = nowUtc;
            visitor.DecisionNote = "Approved and checked in at reception.";
        }
        else
        {
            visitor.ApprovalStatus = VisitorWorkflow.ApprovalPending;
            visitor.PassStatus = VisitorWorkflow.PassNotIssued;
            visitor.Status = VisitorWorkflow.Expected;
            visitor.ExpectedAtUtc = request.ExpectedAtLocal!.Value.ToUniversalTime();
            visitor.DecisionNote = "Awaiting visitor-request approval.";
        }

        int id = _database.SaveVisitor(visitor);
        if (id <= 0)
            throw new InvalidOperationException(
                "The visitor could not be saved. It may duplicate an active request or the database may be unavailable.");
        visitor.Id = id;

        _database.SaveAuditEntry(new AuditEntry
        {
            Username = actor,
            Action = request.CheckInNow ? "VisitorApprovedAndCheckedIn" : "VisitorRequestCreated",
            Target = passId,
            Details = $"visitor={name}, hostPersonId={host.Id}, gate={visitor.Gate}, " +
                      $"approval={visitor.ApprovalStatus}, pass={visitor.PassStatus}, status={visitor.Status}"
        });

        return Task.FromResult(VisitorDtoMapper.Map(visitor));
    }

    private static string NormalizePassType(string? value) =>
        value?.Trim() switch
        {
            "QR" => "QR",
            "RFID" => "RFID",
            _ => "Barcode"
        };

    private static string BuildUniquePassId(IReadOnlyCollection<Visitor> existing)
    {
        var taken = existing.Select(v => v.PassId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int attempt = 0; attempt < 50; attempt++)
        {
            string candidate = VisitorWorkflow.BuildPassId(
                DateTime.Now, Random.Shared.Next(1000, 10000));
            if (!taken.Contains(candidate)) return candidate;
        }
        return $"VIS-{DateTime.Now:yyMMddHHmmssfff}";
    }
}
