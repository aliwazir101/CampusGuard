using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Audit;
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

/// <summary>
/// SEC-1 3b (D13): with a scope, only alerts whose access event or
/// observation camera is in the account's scope.
/// </summary>
public record GetRecentAlertsQuery(int Limit = 100, UserScope? Scope = null) : IRequest<List<AlertDto>>;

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
            .Where(a => ScopeRules.IsUnscoped(request.Scope) ||
                        ScopeRules.AllowsAlert(request.Scope!, _database, a.AccessLogId, a.ObservationGroup))
            .OrderByDescending(a => a.TimestampUtc)
            .ThenByDescending(a => a.Id)
            .ToList();

        return Task.FromResult(list);
    }
}

public record GetAlertObservationsQuery(int AlertId, int Offset = 0, int Limit = 50, UserScope? Scope = null)
    : IRequest<IReadOnlyList<AlertObservation>>;

public sealed class GetAlertObservationsQueryHandler(IFaceDatabase database)
    : IRequestHandler<GetAlertObservationsQuery, IReadOnlyList<AlertObservation>>
{
    public Task<IReadOnlyList<AlertObservation>> Handle(GetAlertObservationsQuery request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ScopeRules.IsUnscoped(request.Scope) &&
            !ScopeRules.AllowsAlert(request.Scope!, database, database.GetAlertById(request.AlertId)))
            return Task.FromResult<IReadOnlyList<AlertObservation>>(Array.Empty<AlertObservation>());

        return Task.FromResult(database.GetAlertObservations(request.AlertId,
            Math.Max(0, request.Offset), Math.Clamp(request.Limit, 1, 100)));
    }
}

[RequiresRole(AccessControl.Operator)]
public record AcknowledgeAlertCommand(int AlertId, string? PerformedBy = null) : IRequest<bool>, IAuthorizedRequest, IScopedRequest
{
    // SEC-1 3b (D13): control-room scope, enforced by AuthorizationBehavior.
    public bool IsInScope(RequestScope scope) =>
        scope.Alert(AlertId);
}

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

        bool acknowledged = _database.AcknowledgeAlert(request.AlertId);
        if (acknowledged)
        {
            _database.SaveAuditEntry(new AuditEntry
            {
                Username = string.IsNullOrWhiteSpace(request.PerformedBy) ? "system" : request.PerformedBy.Trim(),
                Action = AuditActions.AlertAcknowledged,
                Target = $"alert #{request.AlertId}"
            });
        }

        return Task.FromResult(acknowledged);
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

[RequiresRole(AccessControl.Admin)]
public record SaveAlertRuleCommand(AlertRuleDto Rule, string? PerformedBy = null) : IRequest<int>, IAuthorizedRequest;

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

        // OPS-2c: CameraOffline, WorkerStale and DashboardUnreachable carry a threshold.
        if (CampusGuard.Core.Application.SystemHealth.HealthAlertRules.HasThreshold(dto.RuleKey) &&
            !CampusGuard.Core.Application.SystemHealth.HealthAlertRules.IsValidThreshold(dto.ThresholdMinutes))
            throw new ArgumentException(
                $"The threshold must be between {CampusGuard.Core.Application.SystemHealth.HealthAlertRules.MinThresholdMinutes} and " +
                $"{CampusGuard.Core.Application.SystemHealth.HealthAlertRules.MaxThresholdMinutes} minutes.");

        // Copy the stored values: an in-memory store may update this instance on save.
        var stored = _database.GetAlertRules().FirstOrDefault(r => r.Id == dto.Id);
        var before = stored == null ? null : new AlertRule
        {
            Id = stored.Id,
            RuleKey = stored.RuleKey,
            DisplayName = stored.DisplayName,
            Enabled = stored.Enabled,
            Recipients = stored.Recipients,
            CooldownMinutes = stored.CooldownMinutes,
            ThresholdMinutes = stored.ThresholdMinutes
        };
        var after = new AlertRule
        {
            Id = dto.Id,
            RuleKey = dto.RuleKey,
            DisplayName = dto.DisplayName,
            Enabled = dto.Enabled,
            Recipients = dto.Recipients?.Trim() ?? "",
            CooldownMinutes = dto.CooldownMinutes,
            ThresholdMinutes = CampusGuard.Core.Application.SystemHealth.HealthAlertRules.HasThreshold(dto.RuleKey)
                ? dto.ThresholdMinutes
                : 0
        };

        int id = _database.SaveAlertRule(after);

        if (id > 0)
            _database.SaveAuditEntry(RuleAudit(before, after, request.PerformedBy));

        return Task.FromResult(id);
    }

    /// <summary>
    /// Records what changed. Recipient addresses are personal data, so only
    /// their count (and whether the list changed) is written.
    /// </summary>
    internal static AuditEntry RuleAudit(AlertRule? before, AlertRule after, string? performedBy)
    {
        static int Count(string? recipients) =>
            (recipients ?? "").Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;

        bool onlyToggle = before != null &&
            before.Enabled != after.Enabled &&
            string.Equals(before.DisplayName, after.DisplayName, StringComparison.Ordinal) &&
            string.Equals(before.Recipients, after.Recipients, StringComparison.Ordinal) &&
            before.CooldownMinutes == after.CooldownMinutes &&
            before.ThresholdMinutes == after.ThresholdMinutes;

        string details = AuditText.Changes(
            ("enabled", before?.Enabled, after.Enabled),
            ("displayName", before?.DisplayName, after.DisplayName),
            ("recipientCount", before == null ? null : Count(before.Recipients), Count(after.Recipients)),
            ("cooldownMinutes", before?.CooldownMinutes, after.CooldownMinutes),
            ("thresholdMinutes", before?.ThresholdMinutes, after.ThresholdMinutes));

        if (before != null &&
            !string.Equals(before.Recipients, after.Recipients, StringComparison.Ordinal) &&
            Count(before.Recipients) == Count(after.Recipients))
            details = details == "no field changes" ? "recipients: changed" : details + "; recipients: changed";

        return new AuditEntry
        {
            Username = string.IsNullOrWhiteSpace(performedBy) ? "system" : performedBy.Trim(),
            Action = onlyToggle
                ? (after.Enabled ? AuditActions.AlertRuleEnabled : AuditActions.AlertRuleDisabled)
                : AuditActions.AlertRuleUpdated,
            Target = after.RuleKey,
            Details = details
        };
    }
}
