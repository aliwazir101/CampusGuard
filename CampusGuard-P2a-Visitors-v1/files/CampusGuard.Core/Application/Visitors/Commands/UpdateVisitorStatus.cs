using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Visitors.Commands;

public record VisitorCheckInCommand(int Id, string? PerformedBy = null) : IRequest<bool>;
public record VisitorCheckOutCommand(int Id, string? PerformedBy = null) : IRequest<bool>;

public class VisitorCheckInCommandHandler : IRequestHandler<VisitorCheckInCommand, bool>
{
    private readonly IFaceDatabase _database;

    public VisitorCheckInCommandHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<bool> Handle(VisitorCheckInCommand request, CancellationToken cancellationToken)
    {
        var visitor = _database.GetVisitors().FirstOrDefault(v => v.Id == request.Id)
            ?? throw new ArgumentException("Visitor record not found.");

        if (!VisitorWorkflow.CanCheckIn(visitor.Status))
            throw new ArgumentException(
                $"'{visitor.Name}' cannot be checked in from status '{visitor.Status}'.");

        var nowUtc = DateTime.UtcNow;
        visitor.Status = VisitorWorkflow.CheckedIn;
        visitor.CheckInUtc = nowUtc;
        visitor.ValidUntilUtc = nowUtc.AddHours(visitor.ValidHours);

        if (_database.SaveVisitor(visitor) <= 0)
            throw new InvalidOperationException("The database is unavailable - check-in was NOT saved.");

        _database.SaveAuditEntry(new AuditEntry
        {
            Username = request.PerformedBy ?? "system",
            Action = "VisitorCheckedIn",
            Target = visitor.PassId,
            Details = $"name={visitor.Name}, validUntilUtc={visitor.ValidUntilUtc:yyyy-MM-dd HH:mm}Z"
        });

        return Task.FromResult(true);
    }
}

public class VisitorCheckOutCommandHandler : IRequestHandler<VisitorCheckOutCommand, bool>
{
    private readonly IFaceDatabase _database;

    public VisitorCheckOutCommandHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<bool> Handle(VisitorCheckOutCommand request, CancellationToken cancellationToken)
    {
        var visitor = _database.GetVisitors().FirstOrDefault(v => v.Id == request.Id)
            ?? throw new ArgumentException("Visitor record not found.");

        if (!VisitorWorkflow.CanCheckOut(visitor.Status))
            throw new ArgumentException(
                $"'{visitor.Name}' cannot be checked out from status '{visitor.Status}'.");

        visitor.Status = VisitorWorkflow.CheckedOut;
        visitor.CheckOutUtc = DateTime.UtcNow;

        if (_database.SaveVisitor(visitor) <= 0)
            throw new InvalidOperationException("The database is unavailable - check-out was NOT saved.");

        _database.SaveAuditEntry(new AuditEntry
        {
            Username = request.PerformedBy ?? "system",
            Action = "VisitorCheckedOut",
            Target = visitor.PassId,
            Details = $"name={visitor.Name}"
        });

        return Task.FromResult(true);
    }
}
