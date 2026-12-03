using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Common;

namespace CampusGuard.Core.Application.Alerts;

public record AlertDto(
    int Id,
    DateTime TimestampUtc,
    DateTime TimestampLocal,
    string AlertSource,
    string Message,
    string AlertLevel,
    bool IsAcknowledged,
    int? AccessLogId,
    ObservationAlertGroup? ObservationGroup = null
);

public record AlertRuleDto(
    int Id,
    string RuleKey,
    string DisplayName,
    bool Enabled,
    string Recipients,
    int CooldownMinutes,
    int ThresholdMinutes
);

public record NotificationDto(
    int Id,
    DateTime TimestampLocal,
    string RuleKey,
    string Subject,
    string Channel,
    string Status,
    string? Error
);

public record GetRecentAlertsQuery(int Limit = 100) : IRequest<List<AlertDto>>;

public class GetRecentAlertsQueryHandler : IRequestHandler<GetRecentAlertsQuery, List<AlertDto>>
{
    private readonly IFaceDatabase _database;

    public GetRecentAlertsQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<List<AlertDto>> Handle(GetRecentAlertsQuery request, CancellationToken cancellationToken)
    {
        int limit = Math.Clamp(request.Limit, 1, 500);
        var list = _database.GetRecentAlerts(limit)
            .Select(a => new AlertDto(
                a.Id,
                a.TimestampUtc,
                a.TimestampUtc.ToLocalTime(),
                a.AlertSource,
                a.Message,
                a.AlertLevel,
                a.IsAcknowledged,
                a.AccessLogId,
                _database.GetObservationAlertGroup(a.Id)))
            .OrderByDescending(a => a.TimestampUtc)
            .ThenByDescending(a => a.Id)
            .ToList();

        return Task.FromResult(list);
    }
}

public record GetAlertObservationsQuery(int AlertId, int Offset = 0, int Limit = 50) : IRequest<IReadOnlyList<AlertObservation>>;

public sealed class GetAlertObservationsQueryHandler(IFaceDatabase database)
    : IRequestHandler<GetAlertObservationsQuery, IReadOnlyList<AlertObservation>>
{
    public Task<IReadOnlyList<AlertObservation>> Handle(GetAlertObservationsQuery request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(database.GetAlertObservations(request.AlertId,
            Math.Max(0, request.Offset), Math.Clamp(request.Limit, 1, 100)));
    }
}

public record AcknowledgeAlertCommand(int AlertId) : IRequest<bool>;

public class AcknowledgeAlertCommandHandler : IRequestHandler<AcknowledgeAlertCommand, bool>
{
    private readonly IFaceDatabase _database;

    public AcknowledgeAlertCommandHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<bool> Handle(AcknowledgeAlertCommand request, CancellationToken cancellationToken)
    {
        if (request.AlertId <= 0)
            throw new ArgumentException("A valid alert is required.");

        return Task.FromResult(_database.AcknowledgeAlert(request.AlertId));
    }
}

public record GetAlertRulesQuery() : IRequest<List<AlertRuleDto>>;

public class GetAlertRulesQueryHandler : IRequestHandler<GetAlertRulesQuery, List<AlertRuleDto>>
{
    private readonly IFaceDatabase _database;

    public GetAlertRulesQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<List<AlertRuleDto>> Handle(GetAlertRulesQuery request, CancellationToken cancellationToken)
    {
        var list = _database.GetAlertRules()
            .Select(r => new AlertRuleDto(
                r.Id, r.RuleKey, r.DisplayName, r.Enabled,
                r.Recipients, r.CooldownMinutes, r.ThresholdMinutes))
            .ToList();

        return Task.FromResult(list);
    }
}

public record GetNotificationsQuery(int Limit) : IRequest<List<NotificationDto>>;

public class GetNotificationsQueryHandler : IRequestHandler<GetNotificationsQuery, List<NotificationDto>>
{
    private readonly IFaceDatabase _database;

    public GetNotificationsQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<List<NotificationDto>> Handle(GetNotificationsQuery request, CancellationToken cancellationToken)
    {
        int limit = Math.Clamp(request.Limit, 1, 500);
        var list = _database.GetRecentNotifications(limit)
            .Select(n => new NotificationDto(
                n.Id, n.TimestampUtc.ToLocalTime(), n.RuleKey,
                n.Subject, n.Channel, n.Status, n.Error))
            .ToList();

        return Task.FromResult(list);
    }
}

public record SaveAlertRuleCommand(AlertRuleDto Rule) : IRequest<int>;

public class SaveAlertRuleCommandHandler : IRequestHandler<SaveAlertRuleCommand, int>
{
    private readonly IFaceDatabase _database;

    public SaveAlertRuleCommandHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<int> Handle(SaveAlertRuleCommand request, CancellationToken cancellationToken)
    {
        var dto = request.Rule;

        if (dto.Id <= 0)
            throw new ArgumentException("Alert rules are seeded by the worker and can only be edited, not created here.");

        if (dto.CooldownMinutes < 1)
            throw new ArgumentException("Cooldown must be at least 1 minute.");

        if (string.Equals(dto.RuleKey, "CameraOffline", StringComparison.Ordinal) && dto.ThresholdMinutes < 1)
            throw new ArgumentException("Offline threshold must be at least 1 minute.");

        int id = _database.SaveAlertRule(new AlertRule
        {
            Id = dto.Id,
            RuleKey = dto.RuleKey,
            DisplayName = dto.DisplayName,
            Enabled = dto.Enabled,
            Recipients = dto.Recipients?.Trim() ?? "",
            CooldownMinutes = dto.CooldownMinutes,
            ThresholdMinutes = string.Equals(dto.RuleKey, "CameraOffline", StringComparison.Ordinal)
                ? dto.ThresholdMinutes
                : 0
        });

        return Task.FromResult(id);
    }
}
