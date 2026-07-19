using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Common;

namespace CampusGuard.Core.Application.Alerts;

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
        var list = _database.GetRecentNotifications(request.Limit)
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

        int id = _database.SaveAlertRule(new AlertRule
        {
            Id = dto.Id,
            RuleKey = dto.RuleKey,
            DisplayName = dto.DisplayName,
            Enabled = dto.Enabled,
            Recipients = dto.Recipients?.Trim() ?? "",
            CooldownMinutes = dto.CooldownMinutes,
            ThresholdMinutes = dto.ThresholdMinutes
        });

        return Task.FromResult(id);
    }
}
