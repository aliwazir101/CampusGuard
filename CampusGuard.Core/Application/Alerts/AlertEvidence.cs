using CampusGuard.Core.Application.AccessLogs.Queries;
using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Incidents;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Alerts;

/// <summary>
/// UI-3: what the Alerts page shows beside one chosen alert, read once when
/// the alert is chosen.
/// </summary>
/// <param name="Record">
/// The access log or plate event the alert was raised for, as the All
/// activity page shows it. Null when the alert has none (a device or service
/// alert) or the row is gone.
/// </param>
/// <param name="EvidenceExpired">
/// The record's picture was removed by the retention rule. The record stays.
/// </param>
/// <param name="IncidentId">The incident this alert is linked to, when one exists.</param>
public sealed record AlertEvidenceDto(
    int AlertId,
    ActivityRecordDto? Record,
    bool EvidenceExpired,
    int? IncidentId,
    string? IncidentNumber)
{
    /// <summary>The person on record, for the enrolled photo (<c>/enrollment-photo/{id}</c> checks scope itself).</summary>
    public int? PersonId => Record?.PersonId;
}

/// <summary>
/// UI-3 (decision c): read-only, built from existing database methods. The
/// scope check is the rule <see cref="AcknowledgeAlertCommand"/> uses
/// (<see cref="RequestScope.Alert"/>): an alert the account may not
/// acknowledge has no evidence to show either. A refused or missing alert
/// answers null, never an error.
/// </summary>
public record GetAlertEvidenceQuery(int AlertId, UserScope? Scope = null) : IRequest<AlertEvidenceDto?>;

public sealed class GetAlertEvidenceQueryHandler(IFaceDatabase database)
    : IRequestHandler<GetAlertEvidenceQuery, AlertEvidenceDto?>
{
    private const string CropExpired = "Expired";

    public Task<AlertEvidenceDto?> Handle(GetAlertEvidenceQuery request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (request.AlertId <= 0)
            return Task.FromResult<AlertEvidenceDto?>(null);

        var alert = database.GetAlertById(request.AlertId);
        if (alert == null)
            return Task.FromResult<AlertEvidenceDto?>(null);

        if (!ScopeRules.IsUnscoped(request.Scope) &&
            !new RequestScope(database, request.Scope!).Alert(alert.Id))
            return Task.FromResult<AlertEvidenceDto?>(null);

        ActivityRecordDto? record = null;
        bool expired = false;

        if (alert.AccessLogId is int logId && database.GetAccessLogById(logId) is { } log)
        {
            var person = log.PersonId is int personId ? database.GetPersonById(personId) : null;
            bool revoked = new AccessAuthorityProjection(database).IsRevoked(log);
            record = ActivityRecordMapper.From(log, person, revoked, database.GetCameras().ToList());
            expired = log.EvidenceExpiredUtc.HasValue;
        }
        else if (alert.PlateEventId is int plateId && database.GetPlateEventById(plateId) is { } plate)
        {
            record = ActivityRecordMapper.From(plate, database.GetCameras().ToList());
            expired = plate.EvidenceExpiredUtc.HasValue ||
                      string.Equals(plate.CropStatus, CropExpired, StringComparison.OrdinalIgnoreCase);
        }

        var incident = database.GetIncidentByLink(IncidentLinkTypes.Alert, alert.Id, "");

        return Task.FromResult<AlertEvidenceDto?>(new AlertEvidenceDto(
            alert.Id,
            record,
            expired,
            incident?.Id,
            string.IsNullOrWhiteSpace(incident?.IncidentNumber) ? null : incident!.IncidentNumber));
    }
}
