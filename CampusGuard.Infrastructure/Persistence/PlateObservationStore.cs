using System.Data.Common;
using CampusGuard.Core.Domain.Entities;
using static CampusGuard.Infrastructure.Persistence.ObservationAlertStore;

namespace CampusGuard.Infrastructure.Persistence;

internal static class PlateObservationStore
{
    private const string Schema = @"
CREATE TABLE IF NOT EXISTS PlateObservationReceipts (
    ObservationId {KEY} PRIMARY KEY,
    PlateEventId INTEGER NOT NULL UNIQUE REFERENCES PlateEvents(Id),
    PayloadHash TEXT NOT NULL,
    AlertId INTEGER NULL REFERENCES Alerts(Id),
    NotificationId INTEGER NULL REFERENCES NotificationLog(Id));
";
    internal static readonly string SqliteSchema = Schema.Replace("{KEY}", "TEXT");
    internal static readonly string PostgreSqlSchema = Schema.Replace("{KEY}", "UUID");
    private static object Key(Guid id, bool pg) => pg ? id : id.ToString();
    private static object Value(object? value) => value ?? DBNull.Value;

    internal static PlateObservationReceipt? Find(DbConnection c, Guid id, bool pg, DbTransaction? tx = null)
    {
        using var cmd = Command(c, tx, "SELECT PlateEventId,PayloadHash,AlertId,NotificationId FROM PlateObservationReceipts WHERE ObservationId=@id;", ("id", Key(id, pg)));
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? new(id, reader.GetInt32(0), reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetInt32(2), reader.IsDBNull(3) ? null : reader.GetInt32(3)) : null;
    }
    internal static int Save(DbConnection c, DbTransaction tx, PlateObservation o, bool pg)
    {
        o.Validate();
        if (pg)
        {
            using var gate = Command(c, tx, "SELECT pg_advisory_xact_lock(hashtextextended(@key,0));", ("key", "PlateObservation:" + o.ObservationId));
            gate.ExecuteNonQuery();
        }
        if (Find(c, o.ObservationId, pg, tx) is { } receipt)
        {
            if (receipt.PayloadHash != o.PayloadHash) throw new InvalidOperationException("Plate observation key/payload mismatch.");
            return receipt.PlateEventId;
        }
        using var insert = Command(c, tx, @"
INSERT INTO PlateEvents (TimestampUtc,PlateText,CameraId,Score,Category,Decision,Direction,ClipFile,ObservationSource,CropFile,CropStatus)
VALUES (@time,@plate,@camera,@score,@category,'Observed',@direction,@clip,'PassiveAnpr',@crop,@cropStatus) RETURNING Id;",
            ("time", Time(o.ObservedUtc, pg)), ("plate", o.PlateText), ("camera", o.CameraId), ("score", o.Score),
            ("category", o.Category), ("direction", o.Direction), ("clip", Value(o.ClipFile)), ("crop", Value(o.CropFile)), ("cropStatus", o.CropStatus ?? "Unrecorded"));
        int eventId = Convert.ToInt32(insert.ExecuteScalar());
        int? alertId = null, notificationId = null;
        if (o.AlertMessage != null)
        {
            using var alert = Command(c, tx, @"
INSERT INTO Alerts (TimestampUtc,AlertSource,Message,AlertLevel,IsAcknowledged,AccessLogId,PlateEventId)
VALUES (@time,@camera,@message,'High',@ack,NULL,@plateEvent) RETURNING Id;",
                ("time", Time(o.ObservedUtc, pg)), ("camera", o.CameraId), ("message", o.AlertMessage), ("ack", pg ? (object)false : 0),
                ("plateEvent", eventId));
            alertId = Convert.ToInt32(alert.ExecuteScalar());
        }
        if (o.Notification is { } n)
        {
            // Same advisory key and predicates as the existing external outbox enqueue.
            if (pg)
            {
                using var gate = Command(c, tx, "SELECT pg_advisory_xact_lock(hashtext(@key)::bigint);", ("key", n.IdempotencyKey));
                gate.ExecuteNonQuery();
            }
            var now = DateTime.UtcNow;
            using var existing = Command(c, tx, @"SELECT Id FROM NotificationLog WHERE IdempotencyKey=@key AND
(Status IN ('Pending','Processing') OR TimestampUtc >= @since) ORDER BY Id DESC LIMIT 1;",
                ("key", n.IdempotencyKey), ("since", Time(now.AddMinutes(-Math.Max(1, n.CooldownMinutes)), pg)));
            var found = existing.ExecuteScalar();
            if (found is not null and not DBNull) notificationId = Convert.ToInt32(found);
            else
            {
                using var notification = Command(c, tx, @"
INSERT INTO NotificationLog (TimestampUtc,RuleKey,Subject,Channel,Status,Recipients,Body,AttemptCount,NextAttemptUtc,IdempotencyKey)
VALUES (@time,'BlacklistPlate',@subject,@channel,'Pending',@recipients,@body,0,@time,@key) RETURNING Id;",
                    ("time", Time(now, pg)), ("subject", n.Subject), ("channel", n.Channel), ("recipients", n.Recipients),
                    ("body", n.Body), ("key", n.IdempotencyKey));
                notificationId = Convert.ToInt32(notification.ExecuteScalar());
            }
        }
        using var saveReceipt = Command(c, tx, @"
INSERT INTO PlateObservationReceipts (ObservationId,PlateEventId,PayloadHash,AlertId,NotificationId)
VALUES (@key,@event,@hash,@alert,@notification);", ("key", Key(o.ObservationId, pg)), ("event", eventId),
            ("hash", o.PayloadHash), ("alert", Value(alertId)), ("notification", Value(notificationId)));
        saveReceipt.ExecuteNonQuery();
        return eventId;
    }
}
