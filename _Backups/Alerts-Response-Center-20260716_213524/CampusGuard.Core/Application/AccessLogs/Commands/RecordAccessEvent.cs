using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Hardware;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Common;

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
    string? ClipFile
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

    public RecordAccessEventCommandHandler(
        IFaceDatabase database,
        IHardwareRegistry hardwareRegistry)
    {
        _database = database;
        _hardwareRegistry = hardwareRegistry;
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

        // Liveness can only downgrade a decision, and only when a real
        // liveness verdict exists (camera events carry false until face
        // terminals join via the device gateway).
        if (request.LivenessVerified &&
            request.LivenessScore.HasValue &&
            request.LivenessScore.Value < 0.5)
        {
            decision = "Reject";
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
            ClipFile = request.ClipFile
        };

        log.Id = _database.SaveAccessLog(log);

        // 3. Trigger the door on Grant (hardware adapter pattern).
        if (decision == "Grant")
        {
            string doorDeviceId = $"Door_{request.CameraId}";

            if (_hardwareRegistry.GetAdapter(doorDeviceId) is IDoorControllerAdapter door &&
                door.IsConnected)
            {
                _ = Task.Run(() => door.OpenDoorAsync(), cancellationToken);
            }
        }

        // 4. Alert delivery is owned by the worker's AlertNotificationService
        //    (rule-based, per-subject cooldown, writes NotificationLog - which
        //    is exactly what the /alerts page reads). The old per-event rows
        //    written here into the Alerts and OutboxMessages tables had ZERO
        //    readers anywhere in the solution and grew unbounded on every
        //    VIP/Blacklist event (audit F7), so those writes are removed.
        //    Both tables and their historic rows remain untouched; purge the
        //    old rows manually if you want the space back:
        //      DELETE FROM OutboxMessages; DELETE FROM Alerts;

        return Task.FromResult(log);
    }
}
