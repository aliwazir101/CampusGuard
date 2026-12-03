using System.Data.Common;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using static CampusGuard.Infrastructure.Persistence.ObservationAlertStore;

namespace CampusGuard.Infrastructure.Persistence;

internal static class RecognitionObservationStore
{
    private const string Schema = @"
CREATE TABLE IF NOT EXISTS RecognitionObservations (
    EventId {ID} PRIMARY KEY,
    AccessLogId INTEGER NOT NULL UNIQUE REFERENCES AccessLogs(Id),
    AccessEligible {BOOL} NOT NULL);
";
    internal static readonly string SqliteSchema = Schema.Replace("{ID}", "TEXT").Replace("{BOOL}", "INTEGER");
    internal static readonly string PostgreSqlSchema = Schema.Replace("{ID}", "UUID").Replace("{BOOL}", "BOOLEAN");
    private static object Key(Guid id, bool postgres) => postgres ? id : id.ToString();
    private static object Value(object? value) => value ?? DBNull.Value;

    internal static int? Find(DbConnection c, Guid id, bool postgres, DbTransaction? tx = null)
    {
        using var cmd = Command(c, tx, "SELECT AccessLogId FROM RecognitionObservations WHERE EventId=@key;", ("key", Key(id, postgres)));
        var value = cmd.ExecuteScalar(); return value is null or DBNull ? null : Convert.ToInt32(value);
    }

    internal static bool IsHistorical(DbConnection c, int accessLogId)
    {
        using var cmd = Command(c, null, "SELECT AccessEligible FROM RecognitionObservations WHERE AccessLogId=@id;", ("id", accessLogId));
        var value = cmd.ExecuteScalar(); return value is not null and not DBNull && !Convert.ToBoolean(value);
    }

    // Conservative bound below SQLite's historical 999-parameter ceiling;
    // the same shared SQL is used by PostgreSQL. No single IN list grows with a report.
    private const int ReceiptBatchSize = 500;

    internal static IReadOnlyDictionary<int, bool> GetRevocations(DbConnection c, IReadOnlyCollection<int> accessLogIds)
    {
        var result = new Dictionary<int, bool>();
        foreach (var batch in accessLogIds.Distinct().Chunk(ReceiptBatchSize))
        {
            var values = batch.Select((id, i) => (Name: "id" + i, Value: (object)id)).ToArray();
            string parameters = string.Join(",", values.Select(v => "@" + v.Name));
            using var cmd = Command(c, null,
                $"SELECT AccessLogId, AccessEligible FROM RecognitionObservations WHERE AccessLogId IN ({parameters});", values);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) result.Add(reader.GetInt32(0), !reader.GetBoolean(1));
        }
        // Only return once every chunk succeeded. Never publish partial/missing
        // metadata after a failed query, including failures in later chunks.
        return result;
    }

    internal static void Revoke(DbConnection c, Guid id, bool postgres)
    {
        using var cmd = Command(c, null, "UPDATE RecognitionObservations SET AccessEligible=@eligible WHERE EventId=@key;",
            ("eligible", postgres ? (object)false : 0), ("key", Key(id, postgres)));
        cmd.ExecuteNonQuery();
    }

    internal static RecognitionObservationSaveResult Save(DbConnection c, DbTransaction tx, Guid id,
        AccessLog log, ObservationAlertIntent? intent, bool accessEligible, bool postgres)
    {
        if (id == Guid.Empty || log.EventClassification != EventClassification.Observation)
            throw new ArgumentException("A recognition observation and stable event key are required.");
        if (postgres)
        {
            using var gate = Command(c, tx, "SELECT pg_advisory_xact_lock(hashtextextended(@key,0));", ("key", "RecognitionObservation:" + id));
            gate.ExecuteNonQuery();
        }
        if (Find(c, id, postgres, tx) is int existing) return new(existing, false, null);
        intent?.Validate(log);
        using var insert = Command(c, tx, @"
INSERT INTO AccessLogs (TimestampUtc,PersonId,UnknownPersonId,CameraId,Similarity,IsMatch,Direction,LivenessVerified,LivenessScore,
Decision,Category,ClipFile,EventClassification,VerificationLevel,RelatedEventId,IsSimulated,SnapshotFile)
VALUES (@time,@person,@unknown,@camera,@similarity,@match,@direction,@live,@score,@decision,@category,@clip,@classification,@verification,@related,@simulated,@snapshot)
RETURNING Id;",
            ("time", Time(log.TimestampUtc, postgres)), ("person", Value(log.PersonId)), ("unknown", Value(log.UnknownPersonId)),
            ("camera", log.CameraId), ("similarity", log.Similarity), ("match", postgres ? (object)log.IsMatch : log.IsMatch ? 1 : 0),
            ("direction", log.Direction), ("live", postgres ? (object)log.LivenessVerified : log.LivenessVerified ? 1 : 0),
            ("score", Value(log.LivenessScore)), ("decision", log.Decision), ("category", log.Category), ("clip", Value(log.ClipFile)),
            ("classification", log.EventClassification), ("verification", log.VerificationLevel), ("related", Value(log.RelatedEventId)),
            ("simulated", postgres ? (object)log.IsSimulated : log.IsSimulated ? 1 : 0), ("snapshot", Value(log.SnapshotFile)));
        int eventId = Convert.ToInt32(insert.ExecuteScalar());
        Guid? work = intent == null ? null : ObservationAlertRecoveryStore.Enqueue(c, tx, intent with { AccessLogId = eventId }, postgres);
        using var receipt = Command(c, tx, "INSERT INTO RecognitionObservations (EventId,AccessLogId,AccessEligible) VALUES (@key,@id,@eligible);",
            ("key", Key(id, postgres)), ("id", eventId), ("eligible", postgres ? (object)accessEligible : accessEligible ? 1 : 0));
        receipt.ExecuteNonQuery();
        return new(eventId, true, work);
    }
}
