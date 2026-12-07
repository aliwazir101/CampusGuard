using System.Data.Common;
using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Infrastructure.Persistence;

/// <summary>
/// REC-1 R2: one schema and one set of statements for the template-origin
/// table in both durable providers; MockFaceDatabase keeps the same rows in
/// memory through <see cref="Normalize"/>. The table is additive: a database
/// from an earlier release gains it (empty) on the next start, and every
/// template file that has no row simply has no recorded origin.
/// Callers hold the provider's lock.
/// </summary>
internal static class FaceTemplateSourceStore
{
    private const string Schema = @"
CREATE TABLE IF NOT EXISTS FaceTemplateSources (
    Id {ID},
    PersonId INTEGER NOT NULL,
    SourceKey TEXT NOT NULL,
    FileSha256 TEXT NOT NULL,
    Origin TEXT NOT NULL,
    CameraId INTEGER NULL,
    CameraName TEXT NOT NULL DEFAULT '',
    SourceEventKind TEXT NOT NULL DEFAULT '',
    SourceEventId INTEGER NULL,
    QualityScore {REAL} NULL,
    FaceSizePx INTEGER NULL,
    Sharpness {REAL} NULL,
    DetectionScore {REAL} NULL,
    AddedBy TEXT NOT NULL DEFAULT '',
    AddedUtc {TIME} NOT NULL,
    RemovedUtc {TIME} NULL,
    RemovedBy TEXT NOT NULL DEFAULT '',
    RemovedReason TEXT NOT NULL DEFAULT '');
CREATE INDEX IF NOT EXISTS IX_FaceTemplateSources_Person
    ON FaceTemplateSources(PersonId, Id);
";

    internal static readonly string SqliteSchema = Schema
        .Replace("{ID}", "INTEGER PRIMARY KEY AUTOINCREMENT")
        .Replace("{REAL}", "REAL")
        .Replace("{TIME}", "TEXT");

    internal static readonly string PostgreSqlSchema = Schema
        .Replace("{ID}", "SERIAL PRIMARY KEY")
        .Replace("{REAL}", "DOUBLE PRECISION")
        .Replace("{TIME}", "TIMESTAMPTZ");

    private const string Columns =
        "Id,PersonId,SourceKey,FileSha256,Origin,CameraId,CameraName,SourceEventKind,SourceEventId," +
        "QualityScore,FaceSizePx,Sharpness,DetectionScore,AddedBy,AddedUtc,RemovedUtc,RemovedBy,RemovedReason";

    /// <summary>The values every implementation stores: trimmed, bounded, UTC.</summary>
    internal static FaceTemplateSource Normalize(FaceTemplateSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new FaceTemplateSource
        {
            Id = source.Id,
            PersonId = source.PersonId,
            SourceKey = Clip(source.SourceKey, 400),
            FileSha256 = Clip(source.FileSha256, 64).ToUpperInvariant(),
            Origin = Clip(source.Origin, 20),
            CameraId = source.CameraId,
            CameraName = Clip(source.CameraName, 255),
            SourceEventKind = Clip(source.SourceEventKind, 20),
            SourceEventId = source.SourceEventId,
            QualityScore = Finite(source.QualityScore),
            FaceSizePx = source.FaceSizePx,
            Sharpness = Finite(source.Sharpness),
            DetectionScore = Finite(source.DetectionScore),
            AddedBy = Clip(source.AddedBy, 100),
            AddedUtc = source.AddedUtc.ToUniversalTime(),
            RemovedUtc = source.RemovedUtc?.ToUniversalTime(),
            RemovedBy = Clip(source.RemovedBy, 100),
            RemovedReason = Clip(source.RemovedReason, 100)
        };
    }

    internal static bool IsStorable(FaceTemplateSource source) =>
        source.PersonId > 0 && source.SourceKey.Length > 0 && source.FileSha256.Length > 0 &&
        source.Origin.Length > 0;

    internal static int Save(DbConnection connection, FaceTemplateSource source, bool postgres)
    {
        var row = Normalize(source);
        if (!IsStorable(row))
            return -1;

        using var cmd = ObservationAlertStore.Command(connection, null,
            "INSERT INTO FaceTemplateSources (PersonId,SourceKey,FileSha256,Origin,CameraId,CameraName," +
            "SourceEventKind,SourceEventId,QualityScore,FaceSizePx,Sharpness,DetectionScore,AddedBy,AddedUtc," +
            "RemovedUtc,RemovedBy,RemovedReason) " +
            "VALUES (@person,@key,@sha,@origin,@cameraId,@camera,@kind,@eventId,@quality,@face,@sharp,@det," +
            "@by,@added,@removed,@removedBy,@reason) RETURNING Id;",
            ("person", row.PersonId), ("key", row.SourceKey), ("sha", row.FileSha256), ("origin", row.Origin),
            ("cameraId", Nullable(row.CameraId)), ("camera", row.CameraName), ("kind", row.SourceEventKind),
            ("eventId", Nullable(row.SourceEventId)), ("quality", Nullable(row.QualityScore)),
            ("face", Nullable(row.FaceSizePx)), ("sharp", Nullable(row.Sharpness)),
            ("det", Nullable(row.DetectionScore)), ("by", row.AddedBy),
            ("added", ObservationAlertStore.Time(row.AddedUtc, postgres)),
            ("removed", row.RemovedUtc is DateTime removed ? ObservationAlertStore.Time(removed, postgres) : DBNull.Value),
            ("removedBy", row.RemovedBy), ("reason", row.RemovedReason));

        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    internal static IReadOnlyList<FaceTemplateSource> GetForPerson(DbConnection connection, int personId, bool includeRemoved)
    {
        using var cmd = ObservationAlertStore.Command(connection, null,
            "SELECT " + Columns + " FROM FaceTemplateSources WHERE PersonId=@person" +
            (includeRemoved ? "" : " AND RemovedUtc IS NULL") + " ORDER BY Id;",
            ("person", personId));

        var rows = new List<FaceTemplateSource>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            rows.Add(Read(reader));
        return rows;
    }

    internal static FaceTemplateSource? GetById(DbConnection connection, int id)
    {
        using var cmd = ObservationAlertStore.Command(connection, null,
            "SELECT " + Columns + " FROM FaceTemplateSources WHERE Id=@id;", ("id", id));
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    /// <summary>True when a row that was not yet removed is now marked removed.</summary>
    internal static bool MarkRemoved(
        DbConnection connection, int id, string removedBy, string reason, DateTime removedUtc, bool postgres)
    {
        using var cmd = ObservationAlertStore.Command(connection, null,
            "UPDATE FaceTemplateSources SET RemovedUtc=@utc, RemovedBy=@by, RemovedReason=@reason " +
            "WHERE Id=@id AND RemovedUtc IS NULL;",
            ("utc", ObservationAlertStore.Time(removedUtc, postgres)),
            ("by", Clip(removedBy, 100)), ("reason", Clip(reason, 100)), ("id", id));
        return cmd.ExecuteNonQuery() > 0;
    }

    private static FaceTemplateSource Read(DbDataReader r) => new()
    {
        Id = Convert.ToInt32(r.GetValue(0)),
        PersonId = Convert.ToInt32(r.GetValue(1)),
        SourceKey = r.GetString(2),
        FileSha256 = r.GetString(3),
        Origin = r.GetString(4),
        CameraId = r.IsDBNull(5) ? null : Convert.ToInt32(r.GetValue(5)),
        CameraName = r.GetString(6),
        SourceEventKind = r.GetString(7),
        SourceEventId = r.IsDBNull(8) ? null : Convert.ToInt32(r.GetValue(8)),
        QualityScore = r.IsDBNull(9) ? null : Convert.ToDouble(r.GetValue(9)),
        FaceSizePx = r.IsDBNull(10) ? null : Convert.ToInt32(r.GetValue(10)),
        Sharpness = r.IsDBNull(11) ? null : Convert.ToDouble(r.GetValue(11)),
        DetectionScore = r.IsDBNull(12) ? null : Convert.ToDouble(r.GetValue(12)),
        AddedBy = r.GetString(13),
        AddedUtc = ObservationAlertStore.ReadTime(r, 14).ToUniversalTime(),
        RemovedUtc = r.IsDBNull(15) ? null : ObservationAlertStore.ReadTime(r, 15).ToUniversalTime(),
        RemovedBy = r.GetString(16),
        RemovedReason = r.GetString(17)
    };

    internal static string Clip(string? value, int max)
    {
        string text = (value ?? "").Trim();
        return text.Length <= max ? text : text[..max];
    }

    private static double? Finite(double? value) =>
        value is double number && double.IsFinite(number) ? number : null;

    private static object Nullable(int? value) => value is int number ? number : DBNull.Value;

    private static object Nullable(double? value) => value is double number ? number : DBNull.Value;
}
