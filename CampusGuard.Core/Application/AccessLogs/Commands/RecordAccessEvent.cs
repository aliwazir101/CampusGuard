using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Hardware;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Common;
using System.Text.Json;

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

        // 4. Alerts for Blacklist and VIP.
        if (request.Category is PersonCategory.Blacklist or PersonCategory.Vip)
        {
            string name = person?.Name ?? "Person";
            string message =
                $"{request.Category.ToUpperInvariant()} ALERT: {name} detected at {request.CameraId}.";

            var alert = new Alert
            {
                TimestampUtc = DateTime.UtcNow,
                AlertSource = request.CameraId,
                Message = message,
                AlertLevel = request.Category == PersonCategory.Blacklist ? "High" : "Medium",
                IsAcknowledged = false,
                AccessLogId = log.Id
            };

            alert.Id = _database.SaveAlert(alert);

            // 5. Transactional outbox for the notification pipeline.
            _database.SaveOutboxMessage(new OutboxMessage
            {
                Type = "SecurityAlertNotification",
                Content = JsonSerializer.Serialize(new
                {
                    AlertId = alert.Id,
                    Message = message,
                    Source = request.CameraId,
                    Timestamp = DateTime.UtcNow
                })
            });
        }

        return Task.FromResult(log);
    }
}
