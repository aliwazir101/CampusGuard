using System.Data.Common;
using CampusGuard.Core.Application.Incidents;
using CampusGuard.Core.Domain.Entities;
using static CampusGuard.Infrastructure.Persistence.ObservationAlertStore;

namespace CampusGuard.Infrastructure.Persistence;

/// <summary>
/// Runs in the incident-link or alert-admission write transaction. SQLite uses
/// BEGIN IMMEDIATE; PostgreSQL serializes on the existing group row. No file IO.
/// Pending holds protect referenced files before hashing/availability inspection.
/// </summary>
internal static class IncidentGroupEvidenceStore
{
    internal static void LockGroup(DbConnection connection, DbTransaction tx, int alertId, bool postgres)
    {
        if (!postgres) return;
        using var gate = Command(connection, tx,
            "SELECT AlertId FROM ObservationAlertGroups WHERE AlertId=@id FOR UPDATE;", ("id", alertId));
        gate.ExecuteScalar();
    }

    internal static void Synchronize(DbConnection connection, DbTransaction tx, int alertId, bool postgres, int? onlyObservation = null)
    {
        var incidents = new List<int>();
        using (var find = Command(connection, tx,
            "SELECT i.Id FROM IncidentLinks l JOIN Incidents i ON i.Id=l.IncidentId " +
            "WHERE l.LinkType='Alert' AND l.ReferenceId=@alert AND i.Status IN ('New','Assigned','Investigating');", ("alert", alertId)))
        using (var r = find.ExecuteReader()) while (r.Read()) incidents.Add(r.GetInt32(0));
        if (incidents.Count == 0) return;
        var logs = new List<AccessLog>();
        using (var find = Command(connection, tx,
            "SELECT l.Id,l.SnapshotFile,l.ClipFile FROM ObservationAlertMembers m JOIN AccessLogs l ON l.Id=m.AccessLogId " +
            "WHERE m.AlertId=@alert" + (onlyObservation.HasValue ? " AND l.Id=@log" : "") + " ORDER BY l.Id;",
            ("alert", alertId), ("log", onlyObservation ?? 0)))
        using (var r = find.ExecuteReader()) while (r.Read()) logs.Add(new AccessLog { Id = r.GetInt32(0),
            SnapshotFile = r.IsDBNull(1) ? null : r.GetString(1), ClipFile = r.IsDBNull(2) ? null : r.GetString(2) });
        object now = Time(DateTime.UtcNow, postgres);
        foreach (int incident in incidents)
        foreach (var log in logs)
        {
            using (var link = Command(connection, tx,
                "INSERT INTO IncidentLinks (IncidentId,LinkType,ReferenceId,ReferenceKey,DisplayLabel,CreatedUtc) " +
                "VALUES (@incident,'AccessLog',@log,'',@label,@now) ON CONFLICT DO NOTHING;",
                ("incident", incident), ("log", log.Id), ("label", $"Observation #{log.Id}"), ("now", now))) link.ExecuteNonQuery();
            foreach (var file in ObservationEvidenceReferences.For(log))
            {
                using var hold = Command(connection, tx,
                    "INSERT INTO IncidentEvidence (IncidentId,EvidenceType,StorageArea,FileName,SourceType,SourceId,DisplayName," +
                    "Status,HoldReason,HeldBy,HeldUtc,CreatedUtc,UpdatedUtc) " +
                    "VALUES (@incident,@type,@area,@file,'AccessLog',@log,@label,'Pending',@reason,'system',@now,@now,@now) " +
                    "ON CONFLICT (IncidentId,StorageArea,FileName) DO NOTHING;",
                    ("incident", incident), ("type", file.EvidenceType), ("area", file.StorageArea), ("file", file.FileName),
                    ("log", log.Id), ("label", file.DisplayName), ("reason", "Observation associated with an incident-linked alert group."), ("now", now));
                hold.ExecuteNonQuery(); // never reactivate an explicitly released hold
            }
        }
    }
}
