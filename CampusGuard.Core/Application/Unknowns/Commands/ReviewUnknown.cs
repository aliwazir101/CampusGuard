using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Unknowns.Commands;

[RequiresRole(AccessControl.Operator)]
public record DismissUnknownCommand(int Id, string Note = "", string? PerformedBy = null) : IRequest<bool>, IAuthorizedRequest, IScopedRequest
{
    // SEC-1 3b (D13): control-room scope, enforced by AuthorizationBehavior.
    public bool IsInScope(RequestScope scope) =>
        scope.Unknown(Id);
}
[RequiresRole(AccessControl.Operator)]
public record FlagUnknownCommand(int Id, string Note = "", string? PerformedBy = null) : IRequest<bool>, IAuthorizedRequest, IScopedRequest
{
    // SEC-1 3b (D13): control-room scope, enforced by AuthorizationBehavior.
    public bool IsInScope(RequestScope scope) =>
        scope.Unknown(Id);
}
[RequiresRole(AccessControl.Operator)]
public record UnflagUnknownCommand(int Id, string? PerformedBy = null) : IRequest<bool>, IAuthorizedRequest, IScopedRequest
{
    // SEC-1 3b (D13): control-room scope, enforced by AuthorizationBehavior.
    public bool IsInScope(RequestScope scope) =>
        scope.Unknown(Id);
}
[RequiresRole(AccessControl.Operator)]
public record ReopenUnknownCommand(int Id, string? PerformedBy = null) : IRequest<bool>, IAuthorizedRequest, IScopedRequest
{
    // SEC-1 3b (D13): control-room scope, enforced by AuthorizationBehavior.
    public bool IsInScope(RequestScope scope) =>
        scope.Unknown(Id);
}
[RequiresRole(AccessControl.Operator)]
public record MarkUnknownEnrolledCommand(int Id, int PersonId, string? PerformedBy = null) : IRequest<bool>, IAuthorizedRequest, IScopedRequest
{
    // SEC-1 3b (D13): control-room scope, enforced by AuthorizationBehavior.
    public bool IsInScope(RequestScope scope) =>
        scope.Unknown(Id);
}

/// <summary>Shared load/save/audit plumbing for the four review commands.</summary>
internal static class UnknownReviewHelper
{
    public static UnknownPerson Load(IFaceDatabase database, int id)
        => database.GetUnknownPersonById(id)
           ?? throw new ArgumentException("Unknown-face record not found.");

    public static void SaveOrThrow(IFaceDatabase database, UnknownPerson record, string failure)
    {
        if (database.SaveUnknownPerson(record) <= 0)
            throw new InvalidOperationException(failure);
    }

    public static void Audit(IFaceDatabase database, string action, string? by,
        UnknownPerson record, string details)
    {
        database.SaveAuditEntry(new AuditEntry
        {
            Username = by ?? "system",
            Action = action,
            Target = $"unknown#{record.Id}",
            Details = details
        });
    }
}

public class DismissUnknownCommandHandler : IRequestHandler<DismissUnknownCommand, bool>
{
    private readonly IFaceDatabase _database;
    public DismissUnknownCommandHandler(IFaceDatabase database) { _database = database; }

    public Task<bool> Handle(DismissUnknownCommand request, CancellationToken cancellationToken)
    {
        var record = UnknownReviewHelper.Load(_database, request.Id);

        if (!UnknownLifecycle.CanDismiss(record.Status))
            throw new ArgumentException(
                $"A record with status '{record.Status}' cannot be dismissed.");

        record.Status = UnknownLifecycle.Dismissed;
        record.Note = (request.Note ?? "").Trim();
        record.ReviewedBy = request.PerformedBy ?? "system";
        record.ReviewedUtc = DateTime.UtcNow;

        UnknownReviewHelper.SaveOrThrow(_database, record,
            "The database is unavailable - the dismissal was NOT saved.");
        UnknownReviewHelper.Audit(_database, "UnknownDismissed", request.PerformedBy, record,
            $"camera={record.CameraId}, snapshot={record.BestSnapshotFile}, note={record.Note}");

        return Task.FromResult(true);
    }
}

public class FlagUnknownCommandHandler : IRequestHandler<FlagUnknownCommand, bool>
{
    private readonly IFaceDatabase _database;
    public FlagUnknownCommandHandler(IFaceDatabase database) { _database = database; }

    public Task<bool> Handle(FlagUnknownCommand request, CancellationToken cancellationToken)
    {
        var record = UnknownReviewHelper.Load(_database, request.Id);

        if (!UnknownLifecycle.CanFlag(record.Status))
            throw new ArgumentException(
                $"A record with status '{record.Status}' cannot be flagged.");

        record.Status = UnknownLifecycle.Flagged;
        record.Note = (request.Note ?? "").Trim();
        record.ReviewedBy = request.PerformedBy ?? "system";
        record.ReviewedUtc = DateTime.UtcNow;

        UnknownReviewHelper.SaveOrThrow(_database, record,
            "The database is unavailable - the flag was NOT saved.");
        UnknownReviewHelper.Audit(_database, "UnknownFlagged", request.PerformedBy, record,
            $"camera={record.CameraId}, snapshot={record.BestSnapshotFile}, note={record.Note}");

        return Task.FromResult(true);
    }
}

public class UnflagUnknownCommandHandler : IRequestHandler<UnflagUnknownCommand, bool>
{
    private readonly IFaceDatabase _database;
    public UnflagUnknownCommandHandler(IFaceDatabase database) { _database = database; }

    public Task<bool> Handle(UnflagUnknownCommand request, CancellationToken cancellationToken)
    {
        var record = UnknownReviewHelper.Load(_database, request.Id);

        if (!UnknownLifecycle.CanUnflag(record.Status))
            throw new ArgumentException(
                $"A record with status '{record.Status}' cannot be unflagged.");

        record.Status = UnknownLifecycle.New;
        record.ReviewedBy = request.PerformedBy ?? "system";
        record.ReviewedUtc = DateTime.UtcNow;

        UnknownReviewHelper.SaveOrThrow(_database, record,
            "The database is unavailable - the change was NOT saved.");
        UnknownReviewHelper.Audit(_database, "UnknownUnflagged", request.PerformedBy, record,
            $"camera={record.CameraId}, snapshot={record.BestSnapshotFile}");

        return Task.FromResult(true);
    }
}

public class ReopenUnknownCommandHandler : IRequestHandler<ReopenUnknownCommand, bool>
{
    private readonly IFaceDatabase _database;
    public ReopenUnknownCommandHandler(IFaceDatabase database) { _database = database; }

    public Task<bool> Handle(ReopenUnknownCommand request, CancellationToken cancellationToken)
    {
        var record = UnknownReviewHelper.Load(_database, request.Id);

        if (!UnknownLifecycle.CanReopen(record.Status))
            throw new ArgumentException(
                $"A record with status '{record.Status}' cannot be reopened.");

        record.Status = UnknownLifecycle.New;
        record.ReviewedBy = request.PerformedBy ?? "system";
        record.ReviewedUtc = DateTime.UtcNow;

        UnknownReviewHelper.SaveOrThrow(_database, record,
            "The database is unavailable - the change was NOT saved.");
        UnknownReviewHelper.Audit(_database, "UnknownReopened", request.PerformedBy, record,
            $"camera={record.CameraId}, snapshot={record.BestSnapshotFile}");

        return Task.FromResult(true);
    }
}

public class MarkUnknownEnrolledCommandHandler : IRequestHandler<MarkUnknownEnrolledCommand, bool>
{
    private readonly IFaceDatabase _database;
    public MarkUnknownEnrolledCommandHandler(IFaceDatabase database) { _database = database; }

    public Task<bool> Handle(MarkUnknownEnrolledCommand request, CancellationToken cancellationToken)
    {
        var record = UnknownReviewHelper.Load(_database, request.Id);

        if (!UnknownLifecycle.CanMarkEnrolled(record.Status))
            throw new ArgumentException("This record is already marked as enrolled.");

        record.Status = UnknownLifecycle.Enrolled;
        record.EnrolledPersonId = request.PersonId;
        record.ReviewedBy = request.PerformedBy ?? "system";
        record.ReviewedUtc = DateTime.UtcNow;

        UnknownReviewHelper.SaveOrThrow(_database, record,
            "The database is unavailable - the change was NOT saved.");
        UnknownReviewHelper.Audit(_database, "UnknownEnrolled", request.PerformedBy, record,
            $"camera={record.CameraId}, snapshot={record.BestSnapshotFile}, personId={request.PersonId}");

        return Task.FromResult(true);
    }
}
