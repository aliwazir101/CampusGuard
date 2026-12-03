using System.Security.Cryptography;
using System.Text;
using CampusGuard.Core.Application.AccessProfiles;
using CampusGuard.Core.Application.Hardware;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Hardware;
using CampusGuard.Core.Domain.Persistence;
using Microsoft.Extensions.Logging;

namespace CampusGuard.Core.Application.Visitors;

public readonly record struct VisitorDoorResult(bool Opened, string State, string Message);

/// <summary>
/// P11a visitor-pass bridge helpers. Visitor identity remains a VisitorId;
/// no synthetic Person row is created. Door actuation consumes only the
/// final persisted formal access event and the database one-shot claim.
/// </summary>
public static class VisitorGateBridge
{
    public static string ReplayKey(
        string passCode,
        string gate,
        string direction,
        DateTime nowUtc,
        string? sourceEventId = null)
    {
        string source = string.IsNullOrWhiteSpace(sourceEventId)
            ? (nowUtc.ToUniversalTime().Ticks /
               TimeSpan.FromSeconds(AccessCorrelationPolicy.CredentialReplayWindowSeconds).Ticks).ToString()
            : sourceEventId.Trim();
        string raw = string.Join("|", "VISITOR", passCode.Trim().ToUpperInvariant(),
            gate.Trim().ToUpperInvariant(), direction.Trim().ToUpperInvariant(), source);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }

    public static async Task<VisitorDoorResult> TryActuateAsync(
        IFaceDatabase database,
        IHardwareRegistry registry,
        ILogger logger,
        int accessLogId,
        CancellationToken cancellationToken)
    {
        var access = database.GetAccessLogById(accessLogId);
        var correlation = database.GetAccessCorrelation(accessLogId);
        if (access == null || correlation?.VisitorId is not int visitorId)
            return new(false, DoorCommandState.Skipped, "Visitor access transaction was not found.");

        if (string.Equals(correlation.DoorCommandState, DoorCommandState.Succeeded, StringComparison.OrdinalIgnoreCase))
            return new(true, DoorCommandState.Succeeded, "Visitor gate transaction was already completed.");
        if (string.Equals(correlation.DoorCommandState, DoorCommandState.Claimed, StringComparison.OrdinalIgnoreCase))
            return new(false, DoorCommandState.Claimed, "Door command is already claimed by another worker.");
        if (string.Equals(correlation.DoorCommandState, DoorCommandState.Failed, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(correlation.DoorCommandState, DoorCommandState.Skipped, StringComparison.OrdinalIgnoreCase))
            return new(false, correlation.DoorCommandState,
                string.IsNullOrWhiteSpace(correlation.DoorCommandError)
                    ? "Visitor door command is terminal and cannot be repeated."
                    : correlation.DoorCommandError);

        var visitor = database.GetVisitorById(visitorId);
        if (visitor == null)
        {
            const string reason = "Visitor record is missing at final door-command evaluation.";
            database.MarkDoorCommandSkipped(accessLogId, correlation.Version, reason, DateTime.UtcNow);
            return new(false, DoorCommandState.Skipped, reason);
        }

        bool isEntry = string.Equals(access.Direction, "Entry", StringComparison.OrdinalIgnoreCase);
        bool isExit = string.Equals(access.Direction, "Exit", StringComparison.OrdinalIgnoreCase);
        bool lifecycleValid =
            (isEntry && string.Equals(visitor.Status, VisitorWorkflow.CheckedIn, StringComparison.OrdinalIgnoreCase) &&
             string.Equals(visitor.PassStatus, VisitorWorkflow.PassActive, StringComparison.OrdinalIgnoreCase) &&
             visitor.ValidUntilUtc.HasValue && visitor.ValidUntilUtc.Value >= DateTime.UtcNow) ||
            (isExit && string.Equals(visitor.Status, VisitorWorkflow.CheckedOut, StringComparison.OrdinalIgnoreCase));

        if (!lifecycleValid || !VisitorWorkflow.GateMatches(visitor.Gate, access.CameraId))
        {
            const string reason = "Visitor lifecycle/gate state is not eligible for physical access.";
            database.MarkDoorCommandSkipped(accessLogId, correlation.Version, reason, DateTime.UtcNow);
            return new(false, DoorCommandState.Skipped, reason);
        }

        if (isEntry)
        {
            try
            {
                var profile = AccessProfilePolicy.EvaluateVisitor(
                    database, visitor, access.CameraId, DateTime.UtcNow);
                if (profile.EnforcementActive && !profile.Allowed)
                {
                    database.CorrelateAccessEvent(accessLogId, null, null, "Reject");
                    database.MarkDoorCommandSkipped(
                        accessLogId, correlation.Version, profile.Reason, DateTime.UtcNow);
                    return new(false, DoorCommandState.Skipped, profile.Reason);
                }
            }
            catch (Exception ex)
            {
                const string reason = "Final visitor access-profile evaluation failed closed.";
                database.CorrelateAccessEvent(accessLogId, null, null, "Reject");
                database.MarkDoorCommandSkipped(accessLogId, correlation.Version, reason, DateTime.UtcNow);
                logger.LogError(ex,
                    "Final visitor access-profile evaluation failed for event #{EventId}.", accessLogId);
                return new(false, DoorCommandState.Skipped, reason);
            }
        }

        string? controllerId = DoorControllerResolver.Resolve(database.GetCameras(), access.CameraId);
        var adapter = string.IsNullOrWhiteSpace(controllerId)
            ? null
            : registry.GetAdapter(controllerId) as IDoorControllerAdapter;

        var policy = DoorAccessPolicy.Evaluate(
            access.EventClassification,
            access.Decision,
            access.VerificationLevel,
            access.IsSimulated,
            adapter?.IsConnected == true,
            adapter?.IsSimulated == true,
            correlation.FaceVerificationRequired,
            correlation.State);

        if (!policy.Open)
        {
            database.MarkDoorCommandSkipped(
                accessLogId, correlation.Version, policy.Explanation, DateTime.UtcNow);
            return new(false, DoorCommandState.Skipped, policy.Explanation);
        }

        string token = Guid.NewGuid().ToString("N");
        if (!database.TryClaimDoorCommand(
                accessLogId, correlation.Version, controllerId!, token, DateTime.UtcNow))
        {
            return new(false, DoorCommandState.Claimed,
                "Door command was already claimed or the persisted visitor state changed.");
        }

        try
        {
            bool opened = await adapter!.OpenDoorAsync().WaitAsync(
                TimeSpan.FromSeconds(CorrelationDefaults.ControllerCommandTimeoutSeconds),
                cancellationToken);
            database.CompleteDoorCommand(
                accessLogId, token, opened,
                opened ? null : "Controller returned failure.", DateTime.UtcNow);
            database.SaveAuditEntry(new AuditEntry
            {
                Username = "system",
                Action = opened ? "VisitorDoorOpened" : "VisitorDoorOpenFailed",
                Target = visitor.PassId,
                Details = $"visitorId={visitor.Id}; accessEventId={accessLogId}; gate={access.CameraId}; controller={controllerId}; direction={access.Direction}"
            });
            return new(opened,
                opened ? DoorCommandState.Succeeded : DoorCommandState.Failed,
                opened ? "Visitor access granted and door opened." : "Controller failed to open.");
        }
        catch (Exception ex)
        {
            string safeError = ex.GetType().Name;
            database.CompleteDoorCommand(
                accessLogId, token, false, safeError, DateTime.UtcNow);
            logger.LogError(ex,
                "Visitor door controller '{Controller}' failed for access event #{EventId}.",
                controllerId, accessLogId);
            return new(false, DoorCommandState.Failed, "Door controller failed.");
        }
    }
}
