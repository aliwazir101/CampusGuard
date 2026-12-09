using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.AccessProfiles;
using CampusGuard.Core.Application.Hardware;
using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Hardware;
using CampusGuard.Core.Domain.Persistence;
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
    string EventClassification = "Observation",
    string VerificationLevel = "Unverified",
    bool LivenessEnforced = false,
    bool IsSimulated = false,
    bool CredentialInvalid = false,
    string? SnapshotFile = null,
    bool FaceVerificationRequired = false,
    string? CredentialReference = null,
    string? CorrelationReplayKey = null,
    string? CameraRuntimeKey = null,
    RecognitionObservationContext? Recognition = null
) : IRequest<AccessLog>;

/// <summary>
/// Persists observations and formal access transactions. P8a makes the
/// credential+face path durable and fail-closed: a face-required card tap is
/// stored as AwaitingFace/Review, correlation finalizes it atomically, and a
/// door command is claimed only from the reloaded final persisted Grant.
/// </summary>
public class RecordAccessEventCommandHandler : IRequestHandler<RecordAccessEventCommand, AccessLog>
{
    private readonly IFaceDatabase _database;
    private readonly IHardwareRegistry _hardwareRegistry;
    private readonly ILogger<RecordAccessEventCommandHandler> _logger;
    private readonly TimeProvider _clock;

    public RecordAccessEventCommandHandler(
        IFaceDatabase database,
        IHardwareRegistry hardwareRegistry,
        ILogger<RecordAccessEventCommandHandler> logger, TimeProvider? clock = null)
    {
        _database = database;
        _hardwareRegistry = hardwareRegistry;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<AccessLog> Handle(
        RecordAccessEventCommand request, CancellationToken cancellationToken)
    {
        var recognition = request.Recognition;
        if (recognition != null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.EventClassification != EventClassification.Observation)
                throw new ArgumentException("Recognition reservations cannot create formal access transactions.");
            if (recognition.IsRetry || !recognition.IsCurrent())
                _database.RevokeRecognitionObservationAuthority(recognition.EventId);
            var committed = _database.GetRecognitionObservation(recognition.EventId);
            if (committed != null) return committed;
            if (recognition.IsRetry && recognition.PreparedLog is { } historical)
            {
                if (historical.Decision == "Grant") historical.Decision = "Review";
                var saved = _database.SaveRecognitionObservation(recognition.EventId, historical, recognition.PreparedIntent, accessEligible: false);
                if (saved.AccessLogId <= 0) throw new IOException("Recognition observation was not committed.");
                // P4.3 owns durable alert admission; never replay correlation or transport.
                return _database.GetAccessLogById(saved.AccessLogId)
                    ?? throw new IOException("Committed recognition observation could not be read.");
            }
        }

        // This durable category is a policy boundary, not a nullable identity
        // convention. Normalize even a contradictory internal caller before any
        // authorization, attendance, watchlist or correlation decisions.
        bool coverageReview = IdentityReview.IsCoverageReview(request.Category);
        if (coverageReview)
            request = request with { PersonId = null, UnknownPersonId = null, IsMatch = false,
                EventClassification = EventClassification.Observation, VerificationLevel = VerificationLevel.Unverified,
                FaceVerificationRequired = false, CredentialInvalid = false, LivenessEnforced = false };
        DateTime nowUtc = _clock.GetUtcNow().UtcDateTime;

        // Lazy safety sweep in addition to the worker's periodic sweep. This
        // keeps timeout semantics correct even when events arrive sparsely.
        try { _database.ExpirePendingAccessCorrelations(nowUtc); }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Access-correlation expiry sweep failed. Continuing fail-closed.");
        }

        string decision;
        Person? person = null;

        if (request.IsMatch && request.PersonId.HasValue)
        {
            person = _database.GetPersonById(request.PersonId.Value);
            if (person == null || !string.Equals(person.Status, "Active", StringComparison.OrdinalIgnoreCase))
                decision = "Reject";
            else if (request.Category == PersonCategory.Blacklist)
                decision = "Reject";
            else
                decision = "Grant";
        }
        else
        {
            decision = "Review";
        }

        if (request.CredentialInvalid)
            decision = "Reject";

        if (request.LivenessEnforced &&
            !request.LivenessVerified &&
            request.LivenessScore.HasValue)
        {
            decision = "Reject";
        }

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

                        if (!authorized && request.IsMatch && request.PersonId.HasValue)
                        {
                            var areaPerson = _database.GetPersonById(request.PersonId.Value);
                            if (areaPerson != null)
                            {
                                var profileDecision = AccessProfilePolicy.EvaluatePerson(
                                    _database, areaPerson, AccessProfileTargetType.RestrictedArea,
                                    area.Id.ToString(), nowUtc);
                                authorized = profileDecision.EnforcementActive && profileDecision.Allowed;
                            }
                        }

                        if (!authorized)
                        {
                            decision = coverageReview ? "Review" : "Reject";
                            violatedArea = area;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                restrictedEnforcementDegraded = true;
                decision = "Review";
                _logger.LogError(ex,
                    "Restricted-area enforcement lookup failed for '{Camera}'. Failing closed.",
                    request.CameraId);
            }
        }

        bool isFormalAccess = string.Equals(
            request.EventClassification, EventClassification.Access,
            StringComparison.OrdinalIgnoreCase);

        // The handler derives the requirement from the persisted device
        // configuration as well as the caller flag. An internal caller may
        // request stricter verification, but it cannot suppress an explicitly
        // mapped AccessVerification/FaceAccess camera.
        bool effectiveFaceVerificationRequired = request.FaceVerificationRequired;
        bool accessConfigurationDegraded = false;
        if (isFormalAccess)
        {
            try
            {
                effectiveFaceVerificationRequired |=
                    AccessCorrelationPolicy.RequiresFace(
                        _database.GetCameras(), request.CameraId);
            }
            catch (Exception ex)
            {
                accessConfigurationDegraded = true;
                decision = "Review";
                _logger.LogError(ex,
                    "Access-point verification configuration lookup failed for '{AccessPoint}'. Failing closed.",
                    request.CameraId);
            }
        }

        AccessProfileDecision? accessProfileDecision = null;
        bool accessProfileLookupFailed = false;
        if (isFormalAccess && person != null &&
            string.Equals(decision, "Grant", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                accessProfileDecision = AccessProfilePolicy.EvaluatePerson(
                    _database, person, AccessProfileTargetType.AccessPoint, request.CameraId, nowUtc);
                if (accessProfileDecision.EnforcementActive && !accessProfileDecision.Allowed)
                    decision = "Reject";
            }
            catch (Exception ex)
            {
                accessProfileLookupFailed = true;
                decision = "Review";
                _logger.LogError(ex,
                    "Access-profile evaluation failed for person #{PersonId} at '{AccessPoint}'. Failing closed.",
                    person.Id, request.CameraId);
            }
        }

        bool awaitingFace = isFormalAccess &&
            effectiveFaceVerificationRequired &&
            string.Equals(decision, "Grant", StringComparison.OrdinalIgnoreCase);

        string persistedVerification = awaitingFace
            ? VerificationLevel.Unverified
            : request.VerificationLevel;

        if (awaitingFace)
            decision = "Review"; // explicit non-Grant until atomic face finalization

        var log = new AccessLog
        {
            TimestampUtc = nowUtc,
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
            VerificationLevel = persistedVerification,
            IsSimulated = request.IsSimulated,
            SnapshotFile = request.SnapshotFile
        };

        ObservationAlertIntent? admissionIntent = null;
        if (violatedArea != null && !log.IsSimulated && ObservationAlertPolicy.CategoryFor(log) is { } groupCategory)
            admissionIntent = ObservationAlertIntent.Capture(log,
                BuildRestrictedAreaAlert(log, request, person, violatedArea), groupCategory, request.CameraRuntimeKey);
        Guid? admissionWorkId = null;
        bool inserted = true;

        if (recognition != null)
        {
            recognition.PreparedLog = log; recognition.PreparedIntent = admissionIntent;
            bool current = !recognition.IsRetry && recognition.IsCurrent() && !cancellationToken.IsCancellationRequested;
            if (!current && log.Decision == "Grant") log.Decision = "Review";
            var saved = _database.SaveRecognitionObservation(recognition.EventId, log, admissionIntent, current);
            if (saved.AccessLogId <= 0) throw new IOException("Recognition observation was not committed.");
            log.Id = saved.AccessLogId; admissionWorkId = saved.AlertWorkId;
            if (!current || !recognition.IsCurrent() || cancellationToken.IsCancellationRequested)
            {
                _database.RevokeRecognitionObservationAuthority(recognition.EventId);
                return _database.GetAccessLogById(log.Id) ?? log;
            }
            if (!saved.Inserted) return _database.GetAccessLogById(log.Id) ?? log;
        }
        else if (isFormalAccess)
        {
            string credentialReference = string.IsNullOrWhiteSpace(request.CredentialReference)
                ? AccessCorrelationPolicy.FormalEventReference(
                    request.CameraId, request.PersonId)
                : request.CredentialReference!;

            string replayKey = string.IsNullOrWhiteSpace(request.CorrelationReplayKey)
                ? AccessCorrelationPolicy.FormalEventReplayKey(
                    request.CameraId, request.PersonId, request.Direction,
                    request.IsSimulated, nowUtc)
                : request.CorrelationReplayKey!;

            string state;
            DateTime? expiresUtc = null;
            DateTime? completedUtc = null;
            string reason;
            string doorState;

            if (awaitingFace)
            {
                state = AccessCorrelationState.AwaitingFace;
                expiresUtc = nowUtc.AddSeconds(CorrelationDefaults.WindowSeconds);
                reason = "Awaiting face verification from an explicitly mapped access camera.";
                doorState = DoorCommandState.NotRequested;
            }
            else if (string.Equals(decision, "Grant", StringComparison.OrdinalIgnoreCase))
            {
                state = AccessCorrelationState.NotRequired;
                completedUtc = nowUtc;
                reason = "Face verification is not required by this access-point configuration.";
                doorState = DoorCommandState.NotRequested;
            }
            else
            {
                state = AccessCorrelationState.Denied;
                completedUtc = nowUtc;
                reason = accessProfileLookupFailed
                    ? "Access-profile evaluation failed closed."
                    : accessProfileDecision is { EnforcementActive: true, Allowed: false }
                        ? accessProfileDecision.Reason
                        : $"Initial access policy result: {decision}.";
                doorState = DoorCommandState.Skipped;
            }

            var save = _database.SaveAccessLogWithCorrelation(log, new AccessCorrelation
            {
                ReplayKey = replayKey,
                CredentialReference = credentialReference,
                CredentialPersonId = request.PersonId,
                AccessPointId = request.CameraId,
                FaceVerificationRequired = effectiveFaceVerificationRequired,
                State = state,
                StartedUtc = nowUtc,
                ExpiresUtc = expiresUtc,
                CompletedUtc = completedUtc,
                Reason = reason,
                Version = 1,
                DoorCommandState = doorState
            });

            log.Id = save.Id;
            inserted = save.Inserted;

            // Duplicate gateway delivery / double-tap reuses the original
            // persisted transaction. Re-run correlation against that original
            // row because a face observation may have arrived between retries.
            // Door actuation remains one-shot through the database command
            // claim, so this can complete an AwaitingFace transaction but can
            // never command the relay twice.
            if (!inserted)
            {
                var existing = _database.GetAccessLogById(log.Id) ?? log;
                int? duplicateFinalizedAccessId = null;
                try
                {
                    duplicateFinalizedAccessId = TryCorrelate(existing);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex,
                        "Correlation retry failed closed for duplicate access event #{EventId}.",
                        existing.Id);
                    _database.SaveAuditEntry(new AuditEntry
                    {
                        Username = "system",
                        Action = "AccessCorrelationRetryFailedClosed",
                        Details = $"Duplicate delivery for event #{existing.Id}: correlation retry failed closed; no new door command was issued."
                    });
                }

                if (duplicateFinalizedAccessId.HasValue)
                    await TryActuateDoorAsync(
                        duplicateFinalizedAccessId.Value, cancellationToken);

                return _database.GetAccessLogById(existing.Id) ?? existing;
            }
        }
        else if (admissionIntent != null)
        {
            var saved = _database.SaveAccessLogWithAlertIntent(log, admissionIntent);
            log.Id = saved.AccessLogId;
            admissionWorkId = saved.WorkId;
        }
        else
        {
            log.Id = _database.SaveAccessLog(log);
        }

        if (admissionWorkId is { } workId)
        {
            try { _database.TryProcessObservationAlertWork(workId, _clock, cancellationToken); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                // The observation AND intent already committed. The bounded
                // recovery service will retry only admission, not this handler.
                _logger.LogWarning("Alert admission deferred for event #{EventId}; durable work retained ({FailureType}).",
                    log.Id, ex.GetType().Name);
            }
        }
        else if (violatedArea != null && !(log.IsSimulated && ObservationAlertPolicy.CategoryFor(log) != null))
            SaveRestrictedAreaViolation(log, request, person, violatedArea);

        if (restrictedEnforcementDegraded)
            SaveRestrictedAreaDegraded(log, request.CameraId);

        if (accessConfigurationDegraded)
        {
            string message =
                $"ACCESS CONFIGURATION DEGRADED at {Activity.ActivityDevices.DisplayName(request.CameraId)}: face-verification mapping could not be evaluated. " +
                "Transaction failed closed and no door command was issued.";
            _database.SaveAlert(new Alert
            {
                TimestampUtc = log.TimestampUtc,
                AlertSource = request.CameraId,
                Message = message,
                AlertLevel = "High",
                IsAcknowledged = false,
                AccessLogId = log.Id
            });
            _database.SaveAuditEntry(new AuditEntry
            {
                Username = "system",
                Action = "AccessConfigurationFailedClosed",
                Details = message
            });
        }

        if (accessProfileLookupFailed || accessProfileDecision is { EnforcementActive: true, Allowed: false })
        {
            string reason = accessProfileLookupFailed
                ? "Access-profile lookup failed closed."
                : accessProfileDecision!.Reason;
            _database.SaveAuditEntry(new AuditEntry
            {
                Username = "system",
                Action = "AccessProfileDenied",
                Target = request.CameraId,
                Details = $"eventId={log.Id}; personId={request.PersonId}; reason={reason}"
            });
        }

        int? finalizedAccessId = null;
        try
        {
            if (recognition != null && (!recognition.IsCurrent() || cancellationToken.IsCancellationRequested))
                _database.RevokeRecognitionObservationAuthority(recognition.EventId);
            else finalizedAccessId = TryCorrelate(log);
        }
        catch (Exception ex)
        {
            // No empty catch: the access row is already Review/AwaitingFace,
            // so failure is fail-closed and cannot actuate. Persist an audit.
            _logger.LogError(ex,
                "Atomic card/face correlation failed for event #{EventId}; no door command will be issued.",
                log.Id);
            _database.SaveAuditEntry(new AuditEntry
            {
                Username = "system",
                Action = "AccessCorrelationFailedClosed",
                Details = $"Event #{log.Id} at {log.CameraId}: correlation processing failed closed; no door command issued."
            });
        }

        int? actuationTarget = finalizedAccessId;
        if (actuationTarget == null && isFormalAccess && !awaitingFace &&
            string.Equals(decision, "Grant", StringComparison.OrdinalIgnoreCase))
        {
            actuationTarget = log.Id;
        }

        if (actuationTarget.HasValue)
            await TryActuateDoorAsync(actuationTarget.Value, cancellationToken);

        if (request.Category is PersonCategory.Blacklist or PersonCategory.Vip)
            SaveWatchlistAlert(log, request, person);

        return _database.GetAccessLogById(log.Id) ?? log;
    }

    private int? TryCorrelate(AccessLog log)
    {
        if (IdentityReview.IsCoverageReview(log.Category)) return null;
        if (log.EventClassification == EventClassification.Observation && _database.IsRecognitionObservationHistorical(log.Id)) return null;
        var window = TimeSpan.FromSeconds(CorrelationDefaults.WindowSeconds);
        var cameras = _database.GetCameras().ToList();
        var recent = _database.GetRecentAccessLogs(100, includeSimulated: true)
            .Where(row => !IdentityReview.IsCoverageReview(row.Category) &&
                (row.EventClassification != EventClassification.Observation || !_database.IsRecognitionObservationHistorical(row.Id))).ToList();

        bool isAccess = string.Equals(
            log.EventClassification, EventClassification.Access,
            StringComparison.OrdinalIgnoreCase);

        bool SameDirection(AccessLog a, AccessLog b) =>
            string.Equals(a.Direction, b.Direction, StringComparison.OrdinalIgnoreCase);

        bool InWindow(AccessLog a, AccessLog b) =>
            (a.TimestampUtc - b.TimestampUtc).Duration() <= window;

        if (isAccess)
        {
            var correlation = _database.GetAccessCorrelation(log.Id);
            if (correlation == null)
                return null;

            // P8a owns security-critical face verification only when the
            // persisted correlation is AwaitingFace. For explicitly card-only
            // access points, preserve the pre-P8a evidence link between a
            // same-person observation and the formal access row. This is
            // metadata-only: it never changes the NotRequired correlation
            // state and never creates an extra door-actuation target.
            if (string.Equals(correlation.State, AccessCorrelationState.NotRequired,
                    StringComparison.OrdinalIgnoreCase))
            {
                TryLinkLegacyCardOnlyAccess(log, recent, cameras, window);
                return null;
            }

            if (!string.Equals(correlation.State, AccessCorrelationState.AwaitingFace,
                    StringComparison.OrdinalIgnoreCase))
                return null;

            var watcherNames = AccessCorrelationPolicy.GetWatcherNames(cameras, log.CameraId);
            if (watcherNames.Count == 0)
                return null;

            var candidates = recent
                .Where(o => o.Id != log.Id &&
                    string.Equals(o.EventClassification, EventClassification.Observation,
                        StringComparison.OrdinalIgnoreCase) &&
                    o.IsSimulated == log.IsSimulated &&
                    o.RelatedEventId == null &&
                    o.IsMatch && o.PersonId.HasValue &&
                    watcherNames.Contains(o.CameraId) &&
                    SameDirection(o, log) && InWindow(o, log) &&
                    (!correlation.ExpiresUtc.HasValue || o.TimestampUtc <= correlation.ExpiresUtc.Value))
                .OrderBy(o => (o.TimestampUtc - log.TimestampUtc).Duration())
                .ToList();

            // Bind to the single closest eligible face observation. Never
            // cherry-pick a later matching face while ignoring a closer
            // different identity; that would turn an ambiguous passage into
            // a Grant. The closest face either matches exactly or denies.
            var closest = candidates.FirstOrDefault();
            if (closest == null) return null;

            bool identitiesMatch = correlation.CredentialPersonId.HasValue &&
                closest.PersonId == correlation.CredentialPersonId;
            return FinalizeCorrelation(log.Id, closest, identitiesMatch);
        }

        if (!log.IsMatch || !log.PersonId.HasValue)
            return null;

        var myCamera = cameras.FirstOrDefault(c =>
            string.Equals(c.Name, log.CameraId, StringComparison.OrdinalIgnoreCase));

        if (myCamera == null || !myCamera.Enabled ||
            string.IsNullOrWhiteSpace(myCamera.AssociatedAccessPointId))
            return null;

        bool isAtomicAccessWatcher =
            string.Equals(myCamera.OperationalPurpose,
                CameraOperationalPurpose.AccessVerification, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(myCamera.OperationalPurpose,
                CameraOperationalPurpose.FaceAccess, StringComparison.OrdinalIgnoreCase);

        if (!isAtomicAccessWatcher)
        {
            TryLinkLegacyCardOnlyObservation(log, recent, myCamera, window);
            return null;
        }

        string accessPointId = myCamera.AssociatedAccessPointId;

        var candidatesAccess = recent
            .Where(a => a.Id != log.Id &&
                string.Equals(a.EventClassification, EventClassification.Access,
                    StringComparison.OrdinalIgnoreCase) &&
                a.IsSimulated == log.IsSimulated &&
                a.RelatedEventId == null &&
                string.Equals(a.CameraId, accessPointId, StringComparison.OrdinalIgnoreCase) &&
                SameDirection(a, log) && InWindow(a, log))
            .Select(a => new { Log = a, Correlation = _database.GetAccessCorrelation(a.Id) })
            .Where(x => x.Correlation != null &&
                string.Equals(x.Correlation.State, AccessCorrelationState.AwaitingFace,
                    StringComparison.OrdinalIgnoreCase) &&
                (!x.Correlation.ExpiresUtc.HasValue || log.TimestampUtc <= x.Correlation.ExpiresUtc.Value))
            .OrderBy(x => (x.Log.TimestampUtc - log.TimestampUtc).Duration())
            .ToList();

        // A face observation is consumed by the single closest pending
        // credential transaction at this access point. This prevents one
        // face from skipping over a nearer card tap to find a convenient
        // identity match.
        var closestAccess = candidatesAccess.FirstOrDefault();
        if (closestAccess == null) return null;

        bool accessMatches = closestAccess.Correlation!.CredentialPersonId.HasValue &&
            closestAccess.Correlation.CredentialPersonId == log.PersonId;
        return FinalizeCorrelation(closestAccess.Log.Id, log, accessMatches);
    }

    private void TryLinkLegacyCardOnlyAccess(
        AccessLog accessRow,
        IReadOnlyList<AccessLog> recent,
        IReadOnlyList<CameraDevice> cameras,
        TimeSpan window)
    {
        if (!accessRow.PersonId.HasValue)
            return;

        var watcherNames = cameras
            .Where(c => c.Enabled &&
                string.Equals(c.AssociatedAccessPointId, accessRow.CameraId,
                    StringComparison.OrdinalIgnoreCase))
            .Select(c => c.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (watcherNames.Count == 0)
            return;

        // This compatibility path is evidence-only. Bind the single closest
        // eligible observation only when it is the same stable PersonId; do
        // not downgrade or grant based on a camera that policy did not mark
        // as an atomic access-verification source.
        var closest = recent
            .Where(o => o.Id != accessRow.Id &&
                string.Equals(o.EventClassification, EventClassification.Observation,
                    StringComparison.OrdinalIgnoreCase) &&
                o.IsSimulated == accessRow.IsSimulated &&
                o.RelatedEventId == null &&
                o.IsMatch && o.PersonId.HasValue &&
                watcherNames.Contains(o.CameraId) &&
                string.Equals(o.Direction, accessRow.Direction,
                    StringComparison.OrdinalIgnoreCase) &&
                (o.TimestampUtc - accessRow.TimestampUtc).Duration() <= window)
            .OrderBy(o => (o.TimestampUtc - accessRow.TimestampUtc).Duration())
            .FirstOrDefault();

        if (closest == null || closest.PersonId != accessRow.PersonId)
            return;

        LinkLegacyEvidence(accessRow, closest);
    }

    private void TryLinkLegacyCardOnlyObservation(
        AccessLog observation,
        IReadOnlyList<AccessLog> recent,
        CameraDevice camera,
        TimeSpan window)
    {
        if (!observation.PersonId.HasValue ||
            string.IsNullOrWhiteSpace(camera.AssociatedAccessPointId))
            return;

        var closest = recent
            .Where(a => a.Id != observation.Id &&
                string.Equals(a.EventClassification, EventClassification.Access,
                    StringComparison.OrdinalIgnoreCase) &&
                a.IsSimulated == observation.IsSimulated &&
                a.RelatedEventId == null &&
                string.Equals(a.CameraId, camera.AssociatedAccessPointId,
                    StringComparison.OrdinalIgnoreCase) &&
                string.Equals(a.Direction, observation.Direction,
                    StringComparison.OrdinalIgnoreCase) &&
                (a.TimestampUtc - observation.TimestampUtc).Duration() <= window)
            .Select(a => new
            {
                Log = a,
                Correlation = _database.GetAccessCorrelation(a.Id)
            })
            .Where(x => x.Correlation != null &&
                !x.Correlation.FaceVerificationRequired &&
                string.Equals(x.Correlation.State, AccessCorrelationState.NotRequired,
                    StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => (x.Log.TimestampUtc - observation.TimestampUtc).Duration())
            .FirstOrDefault();

        if (closest == null || closest.Log.PersonId != observation.PersonId)
            return;

        LinkLegacyEvidence(closest.Log, observation);
    }

    private void LinkLegacyEvidence(AccessLog accessRow, AccessLog observation)
    {
        string? upgrade =
            accessRow.PersonId.HasValue &&
            string.Equals(accessRow.Decision, "Grant", StringComparison.OrdinalIgnoreCase)
                ? VerificationLevel.Correlated
                : null;

        _database.CorrelateAccessEvent(
            accessRow.Id, observation.Id, upgrade, decision: null);
        _database.CorrelateAccessEvent(
            observation.Id, accessRow.Id, verificationLevel: null, decision: null);

        accessRow.RelatedEventId = observation.Id;
        observation.RelatedEventId = accessRow.Id;
        if (upgrade != null)
            accessRow.VerificationLevel = upgrade;
    }

    private int? FinalizeCorrelation(
        int accessLogId, AccessLog observation, bool identitiesMatch)
    {
        var correlation = _database.GetAccessCorrelation(accessLogId);
        if (correlation == null) return null;

        string reason = identitiesMatch
            ? $"Credential PersonId {correlation.CredentialPersonId} matched face PersonId {observation.PersonId}."
            : $"Credential PersonId {correlation.CredentialPersonId} did not match face PersonId {observation.PersonId}.";

        bool finalized = _database.TryFinalizeAccessCorrelation(
            accessLogId,
            observation.Id,
            observation.PersonId!.Value,
            observation.CameraId,
            identitiesMatch,
            correlation.Version,
            DateTime.UtcNow,
            reason);

        if (!finalized)
            return null; // stale/expired/already handled by another worker


        if (!identitiesMatch)
            RaiseMismatch(accessLogId, observation);

        return accessLogId;
    }

    private async Task TryActuateDoorAsync(int accessLogId, CancellationToken cancellationToken)
    {
        // Re-read both rows AFTER finalization. Never use the mutable object
        // that carried a preliminary Grant/Review earlier in the handler.
        var final = _database.GetAccessLogById(accessLogId);
        var correlation = _database.GetAccessCorrelation(accessLogId);
        if (final == null || correlation == null) return;

        var currentPerson = final.PersonId.HasValue
            ? _database.GetPersonById(final.PersonId.Value)
            : null;
        if (currentPerson == null ||
            !string.Equals(currentPerson.Status, "Active", StringComparison.OrdinalIgnoreCase))
        {
            const string inactiveReason =
                "Person is missing or no longer Active at final door-command evaluation.";
            _database.MarkDoorCommandSkipped(
                accessLogId, correlation.Version, inactiveReason, DateTime.UtcNow);
            _database.SaveAuditEntry(new AuditEntry
            {
                Username = "system",
                Action = "DoorCommandInactivePersonBlocked",
                Details = $"Access event #{accessLogId}: {inactiveReason}"
            });
            return;
        }

        try
        {
            var currentPolicy = AccessProfilePolicy.EvaluatePerson(
                _database, currentPerson, AccessProfileTargetType.AccessPoint, final.CameraId, DateTime.UtcNow);
            if (currentPolicy.EnforcementActive && !currentPolicy.Allowed)
            {
                _database.CorrelateAccessEvent(
                    accessLogId, final.RelatedEventId, verificationLevel: null, decision: "Reject");
                _database.MarkDoorCommandSkipped(
                    accessLogId, correlation.Version, currentPolicy.Reason, DateTime.UtcNow);
                _database.SaveAuditEntry(new AuditEntry
                {
                    Username = "system",
                    Action = "DoorCommandAccessProfileBlocked",
                    Target = final.CameraId,
                    Details = $"eventId={accessLogId}; personId={currentPerson.Id}; reason={currentPolicy.Reason}"
                });
                return;
            }
        }
        catch (Exception ex)
        {
            const string policyFailure = "Final access-profile evaluation failed closed.";
            _database.CorrelateAccessEvent(
                accessLogId, final.RelatedEventId, verificationLevel: null, decision: "Reject");
            _database.MarkDoorCommandSkipped(
                accessLogId, correlation.Version, policyFailure, DateTime.UtcNow);
            _logger.LogError(ex,
                "Final access-profile evaluation failed for access event #{EventId}; no door command issued.",
                accessLogId);
            return;
        }

        string? controllerId = DoorControllerResolver.Resolve(
            _database.GetCameras(), final.CameraId);

        var adapter = string.IsNullOrWhiteSpace(controllerId)
            ? null
            : _hardwareRegistry.GetAdapter(controllerId!) as IDoorControllerAdapter;

        bool connected = adapter?.IsConnected == true;
        bool simulatedController = adapter?.IsSimulated == true;

        var policy = DoorAccessPolicy.Evaluate(
            final.EventClassification,
            final.Decision,
            final.VerificationLevel,
            final.IsSimulated,
            connected,
            simulatedController,
            correlation.FaceVerificationRequired,
            correlation.State);

        if (!policy.Open)
        {
            _database.MarkDoorCommandSkipped(
                accessLogId, correlation.Version, policy.Explanation, DateTime.UtcNow);

            if (policy.Reason is DoorDecisionReason.BlockedNoController or
                DoorDecisionReason.BlockedSimulatedController)
            {
                _logger.LogWarning(
                    "Door command skipped for event #{EventId}: {Reason} Controller='{Controller}'.",
                    accessLogId, policy.Explanation, controllerId ?? "(none)");
            }
            return;
        }

        string token = Guid.NewGuid().ToString("N");
        bool claimed = _database.TryClaimDoorCommand(
            accessLogId, correlation.Version, controllerId!, token, DateTime.UtcNow);

        if (!claimed)
        {
            _database.SaveAuditEntry(new AuditEntry
            {
                Username = "system",
                Action = "DoorCommandDuplicateBlocked",
                Details = $"Access event #{accessLogId}: stale/duplicate door command claim was rejected."
            });
            return;
        }

        try
        {
            bool opened = await adapter!.OpenDoorAsync().WaitAsync(
                TimeSpan.FromSeconds(CorrelationDefaults.ControllerCommandTimeoutSeconds),
                cancellationToken);
            _database.CompleteDoorCommand(
                accessLogId, token, opened,
                opened ? null : "Controller returned failure.", DateTime.UtcNow);

            _database.SaveAuditEntry(new AuditEntry
            {
                Username = "system",
                Action = opened ? "DoorOpened" : "DoorOpenFailed",
                Details = opened
                    ? $"Controller '{controllerId}' opened once for final persisted access event #{accessLogId}."
                    : $"Controller '{controllerId}' failed to open for access event #{accessLogId}."
            });
        }
        catch (Exception ex)
        {
            string safeError = ex.GetType().Name;
            _database.CompleteDoorCommand(
                accessLogId, token, false, safeError, DateTime.UtcNow);
            _logger.LogError(ex,
                "Door controller '{Controller}' failed for access event #{EventId}.",
                controllerId, accessLogId);
            _database.SaveAuditEntry(new AuditEntry
            {
                Username = "system",
                Action = "DoorOpenFailed",
                Details = $"Controller '{controllerId}' threw {safeError} for access event #{accessLogId}."
            });
        }
    }

    private void RaiseMismatch(int accessLogId, AccessLog observation)
    {
        var accessRow = _database.GetAccessLogById(accessLogId);
        var correlation = _database.GetAccessCorrelation(accessLogId);
        if (accessRow == null || correlation == null) return;

        string cardOwner = correlation.CredentialPersonId.HasValue
            ? _database.GetPersonById(correlation.CredentialPersonId.Value)?.Name
                ?? $"Person #{correlation.CredentialPersonId}"
            : "Unknown card";
        string observedFace = observation.PersonId.HasValue
            ? _database.GetPersonById(observation.PersonId.Value)?.Name
                ?? $"Person #{observation.PersonId}"
            : "Unknown";

        string message =
            $"CARD/FACE MISMATCH at {Activity.ActivityDevices.DisplayName(accessRow.CameraId)}: credential belongs to {cardOwner} " +
            $"but mapped camera {Activity.ActivityDevices.DisplayName(observation.CameraId)} observed {observedFace}. Transaction denied.";

        _database.SaveAlert(new Alert
        {
            TimestampUtc = DateTime.UtcNow,
            AlertSource = accessRow.CameraId,
            Message = message,
            AlertLevel = "High",
            IsAcknowledged = false,
            AccessLogId = accessLogId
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

    private static Alert BuildRestrictedAreaAlert(
        AccessLog log, RecordAccessEventCommand request, Person? person, RestrictedArea area)
    {
        string who = person?.Name
            ?? (request.IsMatch ? $"Person #{request.PersonId}" : "UNKNOWN person");
        bool review = IdentityReview.IsCoverageReview(request.Category);
        string message = review
            ? $"RESTRICTED AREA REVIEW: Identity unverified (gallery coverage incomplete) in '{area.Name}' by {Activity.ActivityDevices.DisplayName(request.CameraId)}. " +
              "Authorization cannot be established; operator review required."
            : $"RESTRICTED AREA VIOLATION: {who} detected in '{area.Name}' by {Activity.ActivityDevices.DisplayName(request.CameraId)}. " +
              "Not on the authorization list (default-deny).";
        return new Alert
        {
            TimestampUtc = log.TimestampUtc,
            AlertSource = request.CameraId,
            Message = message,
            AlertLevel = "High",
            IsAcknowledged = false,
            AccessLogId = log.Id
        };
    }

    private void SaveRestrictedAreaViolation(
        AccessLog log, RecordAccessEventCommand request, Person? person, RestrictedArea area)
    {
        var alert = BuildRestrictedAreaAlert(log, request, person, area);
        string message = alert.Message;
        bool review = IdentityReview.IsCoverageReview(request.Category);
        _database.SaveAlert(alert);
        _database.SaveNotification(new NotificationRecord
        {
            TimestampUtc = DateTime.UtcNow,
            RuleKey = review ? "RestrictedAreaReview" : "RestrictedAreaViolation",
            Subject = message,
            Channel = "System",
            Status = "Sent"
        });
    }

    private void SaveRestrictedAreaDegraded(AccessLog log, string source)
    {
        string message =
            $"RESTRICTED AREA ENFORCEMENT DEGRADED at {Activity.ActivityDevices.DisplayName(source)}: policy/database lookup failed. " +
            "Access failed closed and no door was opened.";
        _database.SaveAlert(new Alert
        {
            TimestampUtc = log.TimestampUtc,
            AlertSource = source,
            Message = message,
            AlertLevel = "High",
            IsAcknowledged = false,
            AccessLogId = log.Id
        });
        _database.SaveNotification(new NotificationRecord
        {
            TimestampUtc = DateTime.UtcNow,
            RuleKey = "RestrictedAreaEnforcementDegraded",
            Subject = message,
            Channel = "System",
            Status = "Sent"
        });
        _database.SaveAuditEntry(new AuditEntry
        {
            Username = "system",
            Action = "RestrictedAreaEnforcementDegraded",
            Details = message
        });
    }

    private void SaveWatchlistAlert(
        AccessLog log, RecordAccessEventCommand request, Person? person)
    {
        string name = person?.Name ?? "Person";
        string message = request.Category == PersonCategory.Blacklist
            ? $"Blacklist face detected: {name} at {Activity.ActivityDevices.DisplayName(request.CameraId)}."
            : $"VIP face detected: {name} at {Activity.ActivityDevices.DisplayName(request.CameraId)}.";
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
}
