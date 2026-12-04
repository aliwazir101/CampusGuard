using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.AccessProfiles;
using CampusGuard.Core.Application.Hardware;
using CampusGuard.Core.Application.Visitors.Queries;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Hardware;
using CampusGuard.Core.Domain.Persistence;
using Microsoft.Extensions.Logging;
using static CampusGuard.Core.Application.Visitors.Commands.VisitorCommandSupport;

namespace CampusGuard.Core.Application.Visitors.Commands;

[RequiresRole(AccessControl.Operator)]
public record ApproveVisitorCommand(int Id, string? Note = null, string? PerformedBy = null) : IRequest<VisitorDto>, IAuthorizedRequest, IScopedRequest
{
    // SEC-1 3b (D13): control-room scope, enforced by AuthorizationBehavior.
    public bool IsInScope(RequestScope scope) =>
        scope.Visitor(Id);
}
[RequiresRole(AccessControl.Operator)]
public record RejectVisitorCommand(int Id, string? Note = null, string? PerformedBy = null) : IRequest<VisitorDto>, IAuthorizedRequest, IScopedRequest
{
    // SEC-1 3b (D13): control-room scope, enforced by AuthorizationBehavior.
    public bool IsInScope(RequestScope scope) =>
        scope.Visitor(Id);
}
[RequiresRole(AccessControl.Operator)]
public record RevokeVisitorPassCommand(int Id, string? Note = null, string? PerformedBy = null) : IRequest<VisitorDto>, IAuthorizedRequest, IScopedRequest
{
    // SEC-1 3b (D13): control-room scope, enforced by AuthorizationBehavior.
    public bool IsInScope(RequestScope scope) =>
        scope.Visitor(Id);
}
[RequiresRole(AccessControl.Operator)]
public record VisitorCheckInCommand(int Id, string Gate, string? PerformedBy = null) : IRequest<VisitorDto>, IAuthorizedRequest, IScopedRequest
{
    // SEC-1 3b (D13): control-room scope, enforced by AuthorizationBehavior.
    public bool IsInScope(RequestScope scope) =>
        scope.Visitor(Id);
}
[RequiresRole(AccessControl.Operator)]
public record VisitorCheckOutCommand(int Id, string? PerformedBy = null) : IRequest<VisitorDto>, IAuthorizedRequest, IScopedRequest
{
    // SEC-1 3b (D13): control-room scope, enforced by AuthorizationBehavior.
    public bool IsInScope(RequestScope scope) =>
        scope.Visitor(Id);
}
[RequiresRole(AccessControl.Operator)]
public record ProcessVisitorPassScanCommand(
    string PassCode,
    string Gate,
    string Direction,
    string? PerformedBy = null,
    string? SourceEventId = null,
    bool IsSimulated = false) : IRequest<VisitorPassScanResult>, IAuthorizedRequest, IScopedRequest
{
    // SEC-1 3b (D13): control-room scope, enforced by AuthorizationBehavior.
    public bool IsInScope(RequestScope scope) =>
        scope.Gate(Gate);
}

public record VisitorPassScanResult(bool Success, string Message, VisitorDto? Visitor)
{
    public int? AccessLogId { get; init; }
    public string DoorCommandState { get; init; } = "NotRequested";
}

public class ApproveVisitorCommandHandler : IRequestHandler<ApproveVisitorCommand, VisitorDto>
{
    private readonly IFaceDatabase _database;
    public ApproveVisitorCommandHandler(IFaceDatabase database) => _database = database;

    public Task<VisitorDto> Handle(ApproveVisitorCommand request, CancellationToken cancellationToken)
    {
        var visitor = Get(_database, request.Id);
        if (!VisitorWorkflow.CanApprove(visitor))
            throw new ArgumentException($"Visitor cannot be approved from '{visitor.ApprovalStatus}/{visitor.Status}'.");

        var nowUtc = DateTime.UtcNow;
        DateTime startUtc = visitor.ExpectedAtUtc.HasValue
            ? visitor.ExpectedAtUtc.Value.AddMinutes(-30)
            : nowUtc;
        if (startUtc < nowUtc) startUtc = nowUtc;

        visitor.ApprovalStatus = VisitorWorkflow.ApprovalApproved;
        visitor.ApprovedBy = Actor(request.PerformedBy);
        visitor.ApprovedUtc = nowUtc;
        if (string.IsNullOrWhiteSpace(visitor.PassCode))
            visitor.PassCode = VisitorWorkflow.BuildPassCode();
        visitor.PassStatus = VisitorWorkflow.PassIssued;
        visitor.ValidFromUtc = startUtc;
        visitor.ValidUntilUtc = startUtc.AddHours(visitor.ValidHours);
        visitor.DecisionNote = CleanNote(request.Note, "Approved for the requested visit.");

        Save(_database, visitor, "Visitor approval was changed by another operator.");
        WriteAudit(_database, visitor.ApprovedBy, "VisitorApproved", visitor,
            $"hostPersonId={visitor.HostPersonId}, validFrom={visitor.ValidFromUtc:o}, validUntil={visitor.ValidUntilUtc:o}");
        return Task.FromResult(VisitorDtoMapper.Map(visitor));
    }
}

public class RejectVisitorCommandHandler : IRequestHandler<RejectVisitorCommand, VisitorDto>
{
    private readonly IFaceDatabase _database;
    public RejectVisitorCommandHandler(IFaceDatabase database) => _database = database;

    public Task<VisitorDto> Handle(RejectVisitorCommand request, CancellationToken cancellationToken)
    {
        var visitor = Get(_database, request.Id);
        if (!VisitorWorkflow.CanReject(visitor))
            throw new ArgumentException($"Visitor cannot be rejected from '{visitor.ApprovalStatus}/{visitor.Status}'.");

        visitor.ApprovalStatus = VisitorWorkflow.ApprovalRejected;
        visitor.Status = VisitorWorkflow.Rejected;
        visitor.PassStatus = VisitorWorkflow.PassNotIssued;
        visitor.RejectedBy = Actor(request.PerformedBy);
        visitor.RejectedUtc = DateTime.UtcNow;
        visitor.DecisionNote = CleanNote(request.Note, "Visitor request rejected.");

        Save(_database, visitor, "Visitor request was changed by another operator.");
        WriteAudit(_database, visitor.RejectedBy, "VisitorRejected", visitor, visitor.DecisionNote);
        return Task.FromResult(VisitorDtoMapper.Map(visitor));
    }
}

public class RevokeVisitorPassCommandHandler : IRequestHandler<RevokeVisitorPassCommand, VisitorDto>
{
    private readonly IFaceDatabase _database;
    public RevokeVisitorPassCommandHandler(IFaceDatabase database) => _database = database;

    public Task<VisitorDto> Handle(RevokeVisitorPassCommand request, CancellationToken cancellationToken)
    {
        var visitor = Get(_database, request.Id);
        if (!VisitorWorkflow.CanRevoke(visitor))
            throw new ArgumentException($"Visitor pass cannot be revoked from '{visitor.PassStatus}/{visitor.Status}'.");

        visitor.PassStatus = VisitorWorkflow.PassRevoked;
        visitor.RevokedBy = Actor(request.PerformedBy);
        visitor.RevokedUtc = DateTime.UtcNow;
        visitor.DecisionNote = CleanNote(request.Note, "Visitor pass revoked.");
        if (visitor.Status == VisitorWorkflow.Expected)
            visitor.Status = VisitorWorkflow.Cancelled;

        Save(_database, visitor, "Visitor pass was changed by another operator.");
        WriteAudit(_database, visitor.RevokedBy, "VisitorPassRevoked", visitor, visitor.DecisionNote);
        return Task.FromResult(VisitorDtoMapper.Map(visitor));
    }
}

public class VisitorCheckInCommandHandler : IRequestHandler<VisitorCheckInCommand, VisitorDto>
{
    private readonly IFaceDatabase _database;
    public VisitorCheckInCommandHandler(IFaceDatabase database) => _database = database;

    public Task<VisitorDto> Handle(VisitorCheckInCommand request, CancellationToken cancellationToken)
    {
        var visitor = Get(_database, request.Id);
        CheckIn(_database, visitor, request.Gate, Actor(request.PerformedBy));
        return Task.FromResult(VisitorDtoMapper.Map(visitor));
    }

    internal static void CheckIn(IFaceDatabase database, Visitor visitor, string gate, string actor)
    {
        var nowUtc = DateTime.UtcNow;
        var decision = VisitorWorkflow.EvaluateCheckIn(visitor, nowUtc, gate);
        if (!decision.Allowed) throw new ArgumentException(decision.Reason);

        var accessProfileDecision = AccessProfilePolicy.EvaluateVisitor(database, visitor, gate, nowUtc);
        if (accessProfileDecision.EnforcementActive && !accessProfileDecision.Allowed)
            throw new ArgumentException(accessProfileDecision.Reason);

        visitor.Status = VisitorWorkflow.CheckedIn;
        visitor.PassStatus = VisitorWorkflow.PassActive;
        visitor.CheckInUtc = nowUtc;
        visitor.DecisionNote = "Pass validated and visitor checked in.";
        Save(database, visitor, "Visitor check-in was already processed by another operator.");
        WriteAudit(database, actor, "VisitorCheckedIn", visitor, $"gate={gate}, passType={visitor.PassType}");
    }
}

public class VisitorCheckOutCommandHandler : IRequestHandler<VisitorCheckOutCommand, VisitorDto>
{
    private readonly IFaceDatabase _database;
    public VisitorCheckOutCommandHandler(IFaceDatabase database) => _database = database;

    public Task<VisitorDto> Handle(VisitorCheckOutCommand request, CancellationToken cancellationToken)
    {
        var visitor = Get(_database, request.Id);
        CheckOut(_database, visitor, Actor(request.PerformedBy));
        return Task.FromResult(VisitorDtoMapper.Map(visitor));
    }

    internal static void CheckOut(IFaceDatabase database, Visitor visitor, string actor)
    {
        var decision = VisitorWorkflow.EvaluateCheckOut(visitor);
        if (!decision.Allowed) throw new ArgumentException(decision.Reason);

        visitor.Status = VisitorWorkflow.CheckedOut;
        visitor.CheckOutUtc = DateTime.UtcNow;
        if (visitor.PassStatus != VisitorWorkflow.PassRevoked)
            visitor.PassStatus = VisitorWorkflow.PassCompleted;
        visitor.DecisionNote = "Visitor checked out.";
        Save(database, visitor, "Visitor check-out was already processed by another operator.");
        WriteAudit(database, actor, "VisitorCheckedOut", visitor, $"passStatus={visitor.PassStatus}");
    }
}

public class ProcessVisitorPassScanCommandHandler
    : IRequestHandler<ProcessVisitorPassScanCommand, VisitorPassScanResult>
{
    private readonly IFaceDatabase _database;
    private readonly IHardwareRegistry _hardwareRegistry;
    private readonly ILogger<ProcessVisitorPassScanCommandHandler> _logger;

    public ProcessVisitorPassScanCommandHandler(
        IFaceDatabase database,
        IHardwareRegistry hardwareRegistry,
        ILogger<ProcessVisitorPassScanCommandHandler> logger)
    {
        _database = database;
        _hardwareRegistry = hardwareRegistry;
        _logger = logger;
    }

    public async Task<VisitorPassScanResult> Handle(
        ProcessVisitorPassScanCommand request, CancellationToken cancellationToken)
    {
        string code = VisitorWorkflow.NormalizePassCode(request.PassCode);
        string gate = (request.Gate ?? string.Empty).Trim();
        string actor = Actor(request.PerformedBy);
        bool isEntry = string.Equals(request.Direction, "Entry", StringComparison.OrdinalIgnoreCase);
        bool isExit = string.Equals(request.Direction, "Exit", StringComparison.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(code))
            return new(false, "Scan a visitor pass first.", null);
        if (string.IsNullOrWhiteSpace(gate))
            return Deny(code, null, actor, "No gate/access point was selected.", gate, request.Direction);
        if (!isEntry && !isExit)
            return Deny(code, null, actor, "Scan direction must be Entry or Exit.", gate, request.Direction);

        var visitor = _database.GetVisitorByPassCode(code);
        if (visitor == null)
            return Deny(code, null, actor, "Unknown visitor pass.", gate, request.Direction);

        // Test/simulator scans are never allowed to change the official visitor
        // lifecycle or create a formal access transaction. This preserves P7b.
        if (request.IsSimulated)
            return Deny(code, visitor, actor,
                "Simulated visitor gate scans cannot change official visit state or actuate a door.",
                gate, request.Direction);

        string normalizedDirection = isEntry ? "Entry" : "Exit";
        DateTime nowUtc = DateTime.UtcNow;
        string replayKey = VisitorGateBridge.ReplayKey(
            code, gate, normalizedDirection, nowUtc, request.SourceEventId);
        var replay = _database.GetAccessCorrelationByReplayKey(replayKey);
        if (replay?.VisitorId == visitor.Id)
        {
            var replayDoor = await VisitorGateBridge.TryActuateAsync(
                _database, _hardwareRegistry, _logger, replay.AccessLogId, cancellationToken);
            var replayVisitor = _database.GetVisitorById(visitor.Id) ?? visitor;
            return new VisitorPassScanResult(
                replayDoor.Opened,
                replayDoor.Opened
                    ? $"{replayVisitor.Name} gate scan was already processed."
                    : replayDoor.Message,
                VisitorDtoMapper.Map(replayVisitor))
            {
                AccessLogId = replay.AccessLogId,
                DoorCommandState = replayDoor.State
            };
        }

        var devices = _database.GetCameras().ToList();
        if (AccessCorrelationPolicy.RequiresFace(devices, gate))
        {
            return Deny(code, visitor, actor,
                "This gate requires person face correlation; visitor biometric verification is not configured.",
                gate, request.Direction);
        }

        string? controllerId = DoorControllerResolver.Resolve(devices, gate);
        var controller = string.IsNullOrWhiteSpace(controllerId)
            ? null
            : _hardwareRegistry.GetAdapter(controllerId) as IDoorControllerAdapter;
        if (controller == null || !controller.IsConnected || controller.IsSimulated)
        {
            return Deny(code, visitor, actor,
                "No real, connected and explicitly mapped door controller is available for this gate.",
                gate, request.Direction);
        }

        VisitorTransitionDecision lifecycle;
        if (isEntry)
        {
            lifecycle = VisitorWorkflow.EvaluateCheckIn(visitor, nowUtc, gate);
            if (lifecycle.Allowed)
            {
                try
                {
                    var profile = AccessProfilePolicy.EvaluateVisitor(_database, visitor, gate, nowUtc);
                    if (profile.EnforcementActive && !profile.Allowed)
                        lifecycle = VisitorTransitionDecision.Deny(profile.Reason);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex,
                        "Visitor access-profile evaluation failed at gate '{Gate}'.", gate);
                    lifecycle = VisitorTransitionDecision.Deny(
                        "Visitor access-profile evaluation failed closed.");
                }
            }
        }
        else
        {
            // Safe egress is not blocked by an expired profile, but it still
            // requires the configured gate and a visitor currently inside.
            lifecycle = VisitorWorkflow.EvaluateCheckOut(visitor, gate);
        }

        if (!lifecycle.Allowed)
            return Deny(code, visitor, actor, lifecycle.Reason, gate, request.Direction);

        if (isEntry)
        {
            visitor.Status = VisitorWorkflow.CheckedIn;
            visitor.PassStatus = VisitorWorkflow.PassActive;
            visitor.CheckInUtc = nowUtc;
            visitor.DecisionNote = "Visitor pass authorized at a mapped gate; formal entry event committed.";
        }
        else
        {
            visitor.Status = VisitorWorkflow.CheckedOut;
            visitor.CheckOutUtc = nowUtc;
            if (visitor.PassStatus != VisitorWorkflow.PassRevoked)
                visitor.PassStatus = VisitorWorkflow.PassCompleted;
            visitor.DecisionNote = "Visitor pass authorized at a mapped gate; formal exit event committed.";
        }

        var log = new AccessLog
        {
            TimestampUtc = nowUtc,
            PersonId = null,
            UnknownPersonId = null,
            CameraId = gate,
            Similarity = 1,
            IsMatch = true,
            Direction = normalizedDirection,
            LivenessVerified = true,
            LivenessScore = 1,
            Decision = "Grant",
            Category = "Visitor",
            EventClassification = EventClassification.Access,
            VerificationLevel = VerificationLevel.Verified,
            IsSimulated = false
        };

        var correlation = new AccessCorrelation
        {
            ReplayKey = replayKey,
            CredentialReference = AccessCorrelationPolicy.CredentialReference(code),
            CredentialPersonId = null,
            VisitorId = visitor.Id,
            AccessPointId = gate,
            FaceVerificationRequired = false,
            State = AccessCorrelationState.NotRequired,
            StartedUtc = nowUtc,
            CompletedUtc = nowUtc,
            Reason = $"Visitor pass {visitor.PassId} authorized for {log.Direction} at {gate}.",
            Version = 1,
            DoorCommandState = DoorCommandState.NotRequested
        };

        var saved = _database.SaveVisitorAccessTransition(visitor, log, correlation);
        if (saved.AccessLogId <= 0)
        {
            return Deny(code, visitor, actor,
                "Visitor gate transaction conflicted with another scan. Refresh and try again.",
                gate, request.Direction);
        }

        var door = await VisitorGateBridge.TryActuateAsync(
            _database, _hardwareRegistry, _logger, saved.AccessLogId, cancellationToken);
        var updated = _database.GetVisitorById(visitor.Id) ?? visitor;

        _database.SaveAuditEntry(new AuditEntry
        {
            Username = actor,
            Action = door.Opened ? "VisitorPassAccessGranted" : "VisitorPassAccessDoorFailed",
            Target = updated.PassId,
            Details = $"visitorId={updated.Id}; accessEventId={saved.AccessLogId}; gate={gate}; direction={log.Direction}; replay={(saved.Inserted ? "new" : "duplicate")}; doorState={door.State}"
        });

        return new VisitorPassScanResult(
            door.Opened,
            door.Opened
                ? $"{updated.Name} {(isEntry ? "checked in" : "checked out")}; door opened."
                : $"Access event saved, but {door.Message}",
            VisitorDtoMapper.Map(updated))
        {
            AccessLogId = saved.AccessLogId,
            DoorCommandState = door.State
        };
    }

    private VisitorPassScanResult Deny(
        string code,
        Visitor? visitor,
        string actor,
        string reason,
        string gate,
        string direction)
    {
        _database.SaveAuditEntry(new AuditEntry
        {
            Username = actor,
            Action = "VisitorPassScanDenied",
            // An unmatched code may still be a valid pass: keep only its tail.
            Target = visitor?.PassId ?? CampusGuard.Core.Application.Audit.AuditText.MaskTail(code),
            Details = $"visitorId={visitor?.Id}; reason={reason}; gate={gate}; direction={direction}"
        });
        return new(false, reason, visitor == null ? null : VisitorDtoMapper.Map(visitor));
    }
}

internal static class VisitorCommandSupport
{
    public static Visitor Get(IFaceDatabase database, int id) =>
        database.GetVisitorById(id) ?? throw new ArgumentException("Visitor record not found.");

    public static string Actor(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "system" : value.Trim();

    public static string CleanNote(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    public static void Save(IFaceDatabase database, Visitor visitor, string concurrencyMessage)
    {
        int expectedVersion = visitor.Version;
        if (database.SaveVisitor(visitor) <= 0)
            throw new InvalidOperationException(concurrencyMessage);
        visitor.Version = expectedVersion + 1;
    }

    public static void WriteAudit(IFaceDatabase database, string actor, string action, Visitor visitor, string details) =>
        database.SaveAuditEntry(new AuditEntry
        {
            Username = actor,
            Action = action,
            Target = visitor.PassId,
            Details = $"visitorId={visitor.Id}, hostPersonId={visitor.HostPersonId}, {details}"
        });
}

