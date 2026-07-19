using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Hardware;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Application.Hardware;
using Microsoft.Extensions.Logging;

namespace CampusGuard.Core.Application.AccessLogs.Commands;

public record RecordAccessEventCommand(
    int? PersonId,
    int? UnknownPersonId,
    string CameraId,
    double Similarity,
    bool IsMatch,
    string Direction,
    bool LivenessVerified,
    double? LivenessScore,
    string Category,
    string? ClipFile,
    // Trailing optional so existing call sites keep compiling. Defaults
    // implement the core principle: unless a caller SAYS it is a formal
    // access transaction, a recorded event is an observation.
    string EventClassification = "Observation",
    string VerificationLevel = "Unverified",
    // True only when the worker runs LivenessMode=Enforce AND this is a
    // known-person match: a FAILED liveness check (score present,
    // Verified=false) then downgrades the decision to Reject. Log mode
    // and unknown-face events leave decisions untouched.
    bool LivenessEnforced = false,
    // True for simulator / Admin testing-tool events. These are stored
    // (clearly labelled IsSimulated) so demos work, but they can NEVER
    // actuate a physical door - enforced in the door-trigger policy.
    bool IsSimulated = false,
    // True when a KNOWN credential was presented but the credential
    // itself is invalid (revoked / expired / not yet valid). The person
    // may be perfectly active - the CREDENTIAL is what fails, so the
    // decision is forced to Reject (P1 credential model).
    bool CredentialInvalid = false,
    // Exact evidence snapshot file name saved for this event (P1b).
    string? SnapshotFile = null
) : IRequest<AccessLog>;

/// <summary>
/// Persists one discrete access event (the vision pipeline already
/// applies quality gating, identity stabilization and cooldowns, so
/// this handler runs per EVENT, not per frame). The watchlist category
/// arrives from the gallery match - no per-event table scans.
/// </summary>
public class RecordAccessEventCommandHandler : IRequestHandler<RecordAccessEventCommand, AccessLog>
{
    private readonly IFaceDatabase _database;
    private readonly IHardwareRegistry _hardwareRegistry;
    private readonly ILogger<RecordAccessEventCommandHandler> _logger;

    public RecordAccessEventCommandHandler(
        IFaceDatabase database,
        IHardwareRegistry hardwareRegistry,
        ILogger<RecordAccessEventCommandHandler> logger)
    {
        _database = database;
        _hardwareRegistry = hardwareRegistry;
        _logger = logger;
    }

    public Task<AccessLog> Handle(RecordAccessEventCommand request, CancellationToken cancellationToken)
    {
        // 1. Decision policy.
        string decision;
        Person? person = null;

        if (request.IsMatch && request.PersonId.HasValue)
        {
            person = _database.GetPersonById(request.PersonId.Value);

            if (person == null || person.Status != "Active")
                decision = "Reject"; // Unenrolled or deactivated person.
            else if (request.Category == PersonCategory.Blacklist)
                decision = "Reject";
            else
                decision = "Grant";
        }
        else
        {
            decision = "Review"; // Unknown person.
        }

        // P1 credential model: a revoked/expired/not-yet-valid credential
        // must never grant even though the PERSON is known and active -
        // what was presented is the credential, and the credential failed.
        if (request.CredentialInvalid)
        {
            decision = "Reject";
        }

        // Liveness can only downgrade a decision, and only on a REAL
        // failed verdict. Semantics (aligned with the worker and the
        // dashboard): LivenessVerified = the check RAN and PASSED;
        // Score=null = the check never ran (feature off, models
        // missing, face too small) and must never punish anyone. A
        // present score with Verified=false is a FAILED check -
        // presentation-attack suspect. Whether that blocks is the
        // WORKER's policy (LivenessMode), so Log deployments keep
        // collecting evidence without changing a single decision.
        if (request.LivenessEnforced &&
            !request.LivenessVerified &&
            request.LivenessScore.HasValue)
        {
            decision = "Reject";
        }

        // 1b. RESTRICTED AREA default-deny (Phase 5). A face seen by a
        //     RestrictedArea camera is a VIOLATION unless the person is
        //     on that area's authorization list. Unknown faces are
        //     denied by definition. The observation itself stays an
        //     observation - presence is not entry - but its Decision
        //     becomes Reject and a HIGH alert fires after save.
        RestrictedArea? violatedArea = null;
        bool restrictedEnforcementDegraded = false;
        if (string.Equals(request.EventClassification,
                EventClassification.Observation, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var cam = _database.GetCameras().FirstOrDefault(c =>
                    string.Equals(c.Name, request.CameraId, StringComparison.OrdinalIgnoreCase));

                if (cam is { RestrictedAreaId: not null } &&
                    string.Equals(cam.OperationalPurpose,
                        CameraOperationalPurpose.RestrictedArea, StringComparison.OrdinalIgnoreCase))
                {
                    var area = _database.GetRestrictedAreas()
                        .FirstOrDefault(a => a.Id == cam.RestrictedAreaId.Value);

                    if (area is { Enabled: true })
                    {
                        bool authorized = request.IsMatch && request.PersonId.HasValue &&
                            _database.GetRestrictedAreaMembers(area.Id)
                                .Contains(request.PersonId.Value);

                        if (!authorized)
                        {
                            decision = "Reject";
                            violatedArea = area;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // FAIL CLOSED (spec P0#3): a restricted-area policy/DB
                // lookup failure must never silently allow access. Force
                // the transaction to Review (never Grant, so no door can
                // open) and flag it so a HIGH alert + audit are written
                // after the row is saved. Never an empty catch.
                restrictedEnforcementDegraded = true;
                decision = "Review";
                _logger.LogError(ex,
                    "Restricted-area enforcement lookup FAILED for camera '{Camera}'. " +
                    "Failing closed: transaction set to Review and a high-priority alert raised.",
                    request.CameraId);
            }
        }

        // 2. Persist the access log.
        var log = new AccessLog
        {
            TimestampUtc = DateTime.UtcNow,
            PersonId = request.PersonId,
            UnknownPersonId = request.UnknownPersonId,
            CameraId = request.CameraId,
            Similarity = request.Similarity,
            IsMatch = request.IsMatch,
            Direction = request.Direction,
            LivenessVerified = request.LivenessVerified,
            LivenessScore = request.LivenessScore,
            Decision = decision,
            Category = request.Category,
            ClipFile = request.ClipFile,
            EventClassification = request.EventClassification,
            VerificationLevel = request.VerificationLevel,
            IsSimulated = request.IsSimulated,
            SnapshotFile = request.SnapshotFile
        };

        log.Id = _database.SaveAccessLog(log);

        // 2a. Restricted-area violation alert (needs log.Id for evidence).
        if (violatedArea != null)
        {
            string who = person?.Name
                ?? (request.IsMatch ? $"Person #{request.PersonId}" : "UNKNOWN person");
            string vmsg =
                $"RESTRICTED AREA VIOLATION: {who} detected in '{violatedArea.Name}' " +
                $"by {request.CameraId}. Not on the authorization list (default-deny).";

            _database.SaveAlert(new Alert
            {
                TimestampUtc = log.TimestampUtc,
                AlertSource = request.CameraId,
                Message = vmsg,
                AlertLevel = "High",
                IsAcknowledged = false,
                AccessLogId = log.Id
            });

            _database.SaveNotification(new NotificationRecord
            {
                TimestampUtc = DateTime.UtcNow,
                RuleKey = "RestrictedAreaViolation",
                Subject = vmsg,
                Channel = "System",
                Status = "Sent"
            });
        }

        // 2a-bis. Restricted-area enforcement DEGRADED (fail-closed path).
        if (restrictedEnforcementDegraded)
        {
            string dmsg =
                $"RESTRICTED AREA ENFORCEMENT DEGRADED at {request.CameraId}: policy/database " +
                "lookup failed. Access was failed CLOSED (set to Review) and no door was opened. " +
                "Investigate the restricted-area configuration/database immediately.";

            _database.SaveAlert(new Alert
            {
                TimestampUtc = log.TimestampUtc,
                AlertSource = request.CameraId,
                Message = dmsg,
                AlertLevel = "High",
                IsAcknowledged = false,
                AccessLogId = log.Id
            });
            _database.SaveNotification(new NotificationRecord
            {
                TimestampUtc = DateTime.UtcNow,
                RuleKey = "RestrictedAreaEnforcementDegraded",
                Subject = dmsg,
                Channel = "System",
                Status = "Sent"
            });
            _database.SaveAuditEntry(new AuditEntry
            {
                Username = "system",
                Action = "RestrictedAreaEnforcementDegraded",
                Details = dmsg
            });
        }

        // 2b. CORRELATION (three-stream architecture, Phase 4). One
        //     physical passage must become ONE verified transaction:
        //     a reader tap and the matching face observation at the same
        //     access point, same person, compatible direction, within
        //     CorrelationDefaults.WindowSeconds get linked (reader row =>
        //     Correlated). A DIFFERENT known face at the reader's camera
        //     is a Card/Face Mismatch: the transaction is downgraded to
        //     Review and a security alert is raised. Correlation must
        //     never break event recording, hence the outer guard.
        try
        {
            TryCorrelate(log);
        }
        catch
        {
            // Fail-soft by design.
        }

        // 3. Physical door actuation - evaluated AFTER correlation, from
        //    the FINAL persisted state, through the single pure policy so
        //    every actuation and refusal is auditable. Camera observations,
        //    simulated events, non-Grant/mismatch-Review, unverified grants,
        //    and unmapped controllers are all blocked. There is no
        //    "Door_{CameraId}" convention fallback.
        string? controllerId = ResolveDoorControllerId(log.CameraId);
        bool controllerReady =
            !string.IsNullOrWhiteSpace(controllerId) &&
            _hardwareRegistry.GetAdapter(controllerId!) is IDoorControllerAdapter dc &&
            dc.IsConnected;

        var doorDecision = DoorAccessPolicy.Evaluate(
            log.EventClassification, log.Decision, log.VerificationLevel,
            request.IsSimulated, controllerReady);

        if (doorDecision.Open)
        {
            var adapter = (IDoorControllerAdapter)_hardwareRegistry.GetAdapter(controllerId!)!;
            _ = Task.Run(() => adapter.OpenDoorAsync(), cancellationToken);

            _database.SaveAuditEntry(new AuditEntry
            {
                Username = "system",
                Action = "DoorOpened",
                Details = $"Controller '{controllerId}' opened for access event #{log.Id} " +
                          $"({log.Decision}/{log.VerificationLevel}) at {log.CameraId}."
            });
        }
        else if (doorDecision.Reason == DoorDecisionReason.BlockedNoController)
        {
            // Reachable ONLY after a genuine (non-simulated) Access event
            // was Granted AND Verified/Correlated - i.e. a real passage that
            // could not actuate because no controller is mapped/connected.
            // Record the access result but open nothing (spec P0#4).
            _logger.LogWarning(
                "Access GRANTED for event #{Id} at '{Camera}' but NO mapped/connected door " +
                "controller (mapping='{Controller}'). No door opened - configuration gap.",
                log.Id, log.CameraId, controllerId ?? "(none)");

            _database.SaveAuditEntry(new AuditEntry
            {
                Username = "system",
                Action = "DoorConfigWarning",
                Details = $"Access event #{log.Id} at {log.CameraId} was granted and verified but " +
                          $"no connected controller is mapped (mapping='{controllerId ?? "(none)"}'). " +
                          "No door was opened."
            });
        }

        // 4. Persist one operational alert for watchlist face events.
        //    Email delivery remains owned by AlertNotificationService in the
        //    worker; this row powers the Alerts & Response Center and keeps the
        //    real AccessLog relationship. No outbox row is created here because
        //    the current solution has no outbox processor.
        if (request.Category is PersonCategory.Blacklist or PersonCategory.Vip)
        {
            string name = person?.Name ?? "Person";
            string message = request.Category == PersonCategory.Blacklist
                ? $"Blacklist face detected: {name} at {request.CameraId}."
                : $"VIP face detected: {name} at {request.CameraId}.";

            _database.SaveAlert(new Alert
            {
                TimestampUtc = log.TimestampUtc,
                AlertSource = request.CameraId,
                Message = message,
                AlertLevel = request.Category == PersonCategory.Blacklist ? "High" : "Medium",
                IsAcknowledged = false,
                AccessLogId = log.Id
            });
        }

        return Task.FromResult(log);
    }

    /// <summary>
    /// The explicit controller id mapped to the access device that
    /// produced this event (the reader/terminal camera whose Name equals
    /// log.CameraId). Returns null/empty when no controller is mapped -
    /// deliberately NO "Door_{CameraId}" fallback. Kept tiny and pure so
    /// it is unit-testable via DoorControllerResolver.
    /// </summary>
    private string? ResolveDoorControllerId(string accessDeviceName) =>
        DoorControllerResolver.Resolve(_database.GetCameras(), accessDeviceName);

    private void TryCorrelate(AccessLog log)
    {
        var window = TimeSpan.FromSeconds(CorrelationDefaults.WindowSeconds);
        var cameras = _database.GetCameras().ToList();

        bool isAccess = string.Equals(
            log.EventClassification, EventClassification.Access, StringComparison.OrdinalIgnoreCase);

        bool SameDirection(AccessLog a, AccessLog b) =>
            string.Equals(a.Direction, b.Direction, StringComparison.OrdinalIgnoreCase);

        bool InWindow(AccessLog a, AccessLog b) =>
            (a.TimestampUtc - b.TimestampUtc).Duration() <= window;

        var recent = _database.GetRecentAccessLogs(60).ToList();

        if (isAccess)
        {
            // Reader/terminal transaction: look for the face observation
            // from the camera(s) explicitly WATCHING this access point.
            var watcherNames = cameras
                .Where(c => string.Equals(
                    c.AssociatedAccessPointId, log.CameraId, StringComparison.OrdinalIgnoreCase))
                .Select(c => c.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (watcherNames.Count == 0)
                return;

            var candidates = recent
                .Where(o => o.Id != log.Id &&
                            string.Equals(o.EventClassification, EventClassification.Observation, StringComparison.OrdinalIgnoreCase) &&
                            o.RelatedEventId == null &&
                            o.IsMatch && o.PersonId.HasValue &&
                            watcherNames.Contains(o.CameraId) &&
                            SameDirection(o, log) && InWindow(o, log))
                .OrderBy(o => (o.TimestampUtc - log.TimestampUtc).Duration())
                .ToList();

            var same = candidates.FirstOrDefault(o => o.PersonId == log.PersonId);
            if (same != null && log.PersonId.HasValue)
            {
                string? upgrade = string.Equals(log.Decision, "Grant", StringComparison.OrdinalIgnoreCase)
                    ? VerificationLevel.Correlated : null;
                _database.CorrelateAccessEvent(log.Id, same.Id, upgrade, null);
                _database.CorrelateAccessEvent(same.Id, log.Id, null, null);
                log.RelatedEventId = same.Id;
                if (upgrade != null) log.VerificationLevel = upgrade;
                return;
            }

            var different = candidates.FirstOrDefault(o =>
                log.PersonId.HasValue && o.PersonId != log.PersonId);
            if (different != null)
                RaiseMismatch(accessRow: log, observation: different);
        }
        else
        {
            // Face observation: look for a pending transaction on the
            // access point THIS camera is configured to watch.
            if (!log.IsMatch || !log.PersonId.HasValue)
                return;

            var myCamera = cameras.FirstOrDefault(c =>
                string.Equals(c.Name, log.CameraId, StringComparison.OrdinalIgnoreCase));
            string assoc = myCamera?.AssociatedAccessPointId ?? "";
            if (string.IsNullOrWhiteSpace(assoc))
                return;

            var candidates = recent
                .Where(a => a.Id != log.Id &&
                            string.Equals(a.EventClassification, EventClassification.Access, StringComparison.OrdinalIgnoreCase) &&
                            a.RelatedEventId == null &&
                            string.Equals(a.CameraId, assoc, StringComparison.OrdinalIgnoreCase) &&
                            SameDirection(a, log) && InWindow(a, log))
                .OrderBy(a => (a.TimestampUtc - log.TimestampUtc).Duration())
                .ToList();

            var same = candidates.FirstOrDefault(a => a.PersonId == log.PersonId);
            if (same != null)
            {
                string? upgrade = string.Equals(same.Decision, "Grant", StringComparison.OrdinalIgnoreCase)
                    ? VerificationLevel.Correlated : null;
                _database.CorrelateAccessEvent(same.Id, log.Id, upgrade, null);
                _database.CorrelateAccessEvent(log.Id, same.Id, null, null);
                log.RelatedEventId = same.Id;
                return;
            }

            var mismatched = candidates.FirstOrDefault(a =>
                a.PersonId.HasValue && a.PersonId != log.PersonId);
            if (mismatched != null)
                RaiseMismatch(accessRow: mismatched, observation: log);
        }
    }

    /// <summary>
    /// Card owner and the observed face are DIFFERENT known people: the
    /// transaction must not stand as a valid entry. Downgrade it to
    /// Review, link the evidence both ways, and raise a security alert
    /// carrying both identities (spec: never silently accept).
    /// </summary>
    private void RaiseMismatch(AccessLog accessRow, AccessLog observation)
    {
        _database.CorrelateAccessEvent(accessRow.Id, observation.Id, null, "Review");
        _database.CorrelateAccessEvent(observation.Id, accessRow.Id, null, null);
        accessRow.Decision = "Review";
        accessRow.RelatedEventId = observation.Id;

        string cardOwner = accessRow.PersonId.HasValue
            ? _database.GetPersonById(accessRow.PersonId.Value)?.Name ?? $"Person #{accessRow.PersonId}"
            : "Unknown card";
        string observedFace = observation.PersonId.HasValue
            ? _database.GetPersonById(observation.PersonId.Value)?.Name ?? $"Person #{observation.PersonId}"
            : "Unknown";

        string message =
            $"CARD/FACE MISMATCH at {accessRow.CameraId}: credential belongs to {cardOwner} " +
            $"but the camera observed {observedFace} ({accessRow.Direction}). Transaction set to Review.";

        _database.SaveAlert(new Alert
        {
            TimestampUtc = DateTime.UtcNow,
            AlertSource = accessRow.CameraId,
            Message = message,
            AlertLevel = "High",
            IsAcknowledged = false,
            AccessLogId = accessRow.Id
        });

        _database.SaveNotification(new NotificationRecord
        {
            TimestampUtc = DateTime.UtcNow,
            RuleKey = "CardFaceMismatch",
            Subject = message,
            Channel = "System",
            Status = "Sent"
        });
    }
}
