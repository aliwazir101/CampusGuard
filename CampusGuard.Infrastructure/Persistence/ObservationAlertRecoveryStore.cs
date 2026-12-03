using System.Data.Common;
using System.Text.Json;
using CampusGuard.Core.Domain.Entities;
using static CampusGuard.Infrastructure.Persistence.ObservationAlertStore;

namespace CampusGuard.Infrastructure.Persistence;

/// <summary>Typed scheduling metadata for the existing durable OutboxMessages.</summary>
internal static class ObservationAlertRecoveryStore
{
    private const string Schema = @"
CREATE TABLE IF NOT EXISTS ObservationAlertWork (
    OutboxId {ID} PRIMARY KEY REFERENCES OutboxMessages(Id),
    AccessLogId INTEGER NOT NULL UNIQUE REFERENCES AccessLogs(Id),
    State TEXT NOT NULL CHECK (State IN ('Pending','Completed','Failed')),
    Attempts INTEGER NOT NULL DEFAULT 0,
    NextAttemptUtc {TIME} NULL,
    FailureCode TEXT NULL,
    AlertId INTEGER NULL REFERENCES Alerts(Id));
CREATE INDEX IF NOT EXISTS IX_ObservationAlertWork_Due
    ON ObservationAlertWork(State, NextAttemptUtc, AccessLogId);
";
    internal static readonly string SqliteSchema = Schema.Replace("{ID}", "TEXT").Replace("{TIME}", "TEXT");
    internal static readonly string PostgreSqlSchema = Schema.Replace("{ID}", "UUID").Replace("{TIME}", "TIMESTAMPTZ");
    private static object Id(Guid id, bool postgres) => postgres ? id : id.ToString();

    internal static Guid Enqueue(DbConnection c, DbTransaction tx, ObservationAlertIntent intent, bool postgres)
    {
        Guid id = Guid.NewGuid();
        using var outbox = Command(c, tx,
            "INSERT INTO OutboxMessages (Id,Type,Content,CreatedUtc) VALUES (@id,@type,@content,@created);",
            ("id", Id(id, postgres)), ("type", ObservationAlertIntent.WorkType),
            ("content", JsonSerializer.Serialize(intent)), ("created", Time(intent.ObservedUtc, postgres)));
        outbox.ExecuteNonQuery();
        using var work = Command(c, tx,
            "INSERT INTO ObservationAlertWork (OutboxId,AccessLogId,State,Attempts,NextAttemptUtc) " +
            "VALUES (@id,@access,'Pending',0,@due);",
            ("id", Id(id, postgres)), ("access", intent.AccessLogId), ("due", Time(intent.ObservedUtc, postgres)));
        work.ExecuteNonQuery();
        return id;
    }

    internal static IReadOnlyList<Guid> GetDue(DbConnection c, DateTime nowUtc, int limit, bool postgres)
    {
        using var cmd = Command(c, null,
            "SELECT OutboxId FROM ObservationAlertWork WHERE State='Pending' AND NextAttemptUtc<=@now " +
            "ORDER BY NextAttemptUtc, AccessLogId LIMIT @limit;",
            ("now", Time(nowUtc, postgres)), ("limit", Math.Clamp(limit, 1, 100)));
        var result = new List<Guid>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) result.Add(Guid.Parse(reader.GetValue(0).ToString()!));
        return result;
    }

    internal static ObservationAlertWorkResult TryProcess(DbConnection c, DbTransaction tx, Guid id,
        TimeProvider clock, CancellationToken token, bool postgres)
    {
        token.ThrowIfCancellationRequested();
        int accessId, attempts; string state, content, type; DateTime? due; int? alertId;
        using (var cmd = Command(c, tx,
            "SELECT w.AccessLogId,w.State,w.Attempts,w.NextAttemptUtc,w.AlertId,o.Type,o.Content " +
            "FROM ObservationAlertWork w JOIN OutboxMessages o ON o.Id=w.OutboxId WHERE w.OutboxId=@id" +
            (postgres ? " FOR UPDATE OF w SKIP LOCKED;" : ";"), ("id", Id(id, postgres))))
        using (var r = cmd.ExecuteReader())
        {
            if (!r.Read()) return new("NotClaimed", false);
            accessId = r.GetInt32(0); state = r.GetString(1); attempts = r.GetInt32(2);
            due = r.IsDBNull(3) ? null : ReadTime(r, 3); alertId = r.IsDBNull(4) ? null : r.GetInt32(4);
            type = r.GetString(5); content = r.GetString(6);
        }
        DateTime now = clock.GetUtcNow().UtcDateTime;
        if (state != "Pending" || due == null || due > now) return new(state, false, alertId);
        token.ThrowIfCancellationRequested();
        using (var attempt = Command(c, tx, "UPDATE ObservationAlertWork SET Attempts=Attempts+1 WHERE OutboxId=@id;",
            ("id", Id(id, postgres)))) attempt.ExecuteNonQuery();
        attempts++;
        // A failed SQL statement must roll back partial group/notification writes
        // while retaining this attempt's durable backoff (also required by PG).
        tx.Save("observation_admission");
        try
        {
            var intent = JsonSerializer.Deserialize<ObservationAlertIntent>(content);
            if (type != ObservationAlertIntent.WorkType || intent == null || intent.AccessLogId != accessId)
                throw new ArgumentException("Invalid observation alert intent.");
            AccessLog log;
            using (var cmd = Command(c, tx,
                "SELECT TimestampUtc,CameraId,PersonId,IsMatch,Category,EventClassification,IsSimulated FROM AccessLogs WHERE Id=@id;",
                ("id", accessId)))
            using (var r = cmd.ExecuteReader())
            {
                if (!r.Read()) throw new ArgumentException("Missing persisted observation.");
                log = new AccessLog { Id = accessId, TimestampUtc = ReadTime(r, 0), CameraId = r.GetString(1),
                    PersonId = r.IsDBNull(2) ? null : r.GetInt32(2), IsMatch = Convert.ToBoolean(r.GetValue(3)),
                    Category = r.GetString(4), EventClassification = r.GetString(5), IsSimulated = Convert.ToBoolean(r.GetValue(6)) };
            }
            intent.Validate(log);
            token.ThrowIfCancellationRequested();
            var admission = ObservationAlertStore.Save(c, tx, new Alert { AccessLogId = accessId,
                TimestampUtc = intent.ObservedUtc, AlertSource = intent.CameraSource,
                Message = intent.Message, AlertLevel = intent.AlertLevel }, intent.Category, clock,
                cameraRuntimeKey: null, postgres: postgres, frozenCameraKey: intent.CameraKey);
            token.ThrowIfCancellationRequested();
            using (var complete = Command(c, tx,
                "UPDATE ObservationAlertWork SET State='Completed',NextAttemptUtc=NULL,FailureCode=NULL,AlertId=@alert WHERE OutboxId=@id;",
                ("alert", admission.AlertId), ("id", Id(id, postgres)))) complete.ExecuteNonQuery();
            using (var complete = Command(c, tx,
                "UPDATE OutboxMessages SET ProcessedUtc=@now,Error=NULL WHERE Id=@id;",
                ("now", Time(clock.GetUtcNow().UtcDateTime, postgres)), ("id", Id(id, postgres)))) complete.ExecuteNonQuery();
            tx.Release("observation_admission");
            return new("Completed", true, admission.AlertId);
        }
        catch (Exception ex) when (ex is DbException or JsonException or ArgumentException)
        {
            tx.Rollback("observation_admission");
            tx.Release("observation_admission");
            token.ThrowIfCancellationRequested();
            bool permanent = ex is JsonException or ArgumentException;
            bool exhausted = attempts >= ObservationAlertIntent.MaxAttempts;
            string nextState = permanent || exhausted ? "Failed" : "Pending";
            string code = permanent ? "InvalidIntent" : exhausted ? "RetryExhausted" : "AdmissionStorageFailure";
            object next = nextState == "Failed" ? DBNull.Value : Time(now.Add(ObservationAlertIntent.Backoff(attempts)), postgres);
            using (var fail = Command(c, tx,
                "UPDATE ObservationAlertWork SET State=@state,NextAttemptUtc=@next,FailureCode=@code WHERE OutboxId=@id;",
                ("state", nextState), ("next", next), ("code", code), ("id", Id(id, postgres)))) fail.ExecuteNonQuery();
            using (var fail = Command(c, tx, "UPDATE OutboxMessages SET Error=@code WHERE Id=@id;",
                ("code", code), ("id", Id(id, postgres)))) fail.ExecuteNonQuery();
            return new(nextState, true);
        }
    }

    internal static IReadOnlyList<ObservationAlertWork> Inspect(DbConnection c, int limit)
    {
        using var cmd = Command(c, null,
            "SELECT w.OutboxId,w.AccessLogId,w.State,w.Attempts,w.NextAttemptUtc,w.FailureCode,w.AlertId,o.CreatedUtc,o.ProcessedUtc " +
            "FROM ObservationAlertWork w JOIN OutboxMessages o ON o.Id=w.OutboxId ORDER BY w.AccessLogId DESC LIMIT @limit;",
            ("limit", Math.Clamp(limit, 1, 1000)));
        var result = new List<ObservationAlertWork>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) result.Add(new(Guid.Parse(r.GetValue(0).ToString()!), r.GetInt32(1), r.GetString(2), r.GetInt32(3),
            r.IsDBNull(4) ? null : ReadTime(r, 4), r.IsDBNull(5) ? null : r.GetString(5),
            r.IsDBNull(6) ? null : r.GetInt32(6), ReadTime(r, 7), r.IsDBNull(8) ? null : ReadTime(r, 8)));
        return result;
    }
}
