using System.Data.Common;
using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Infrastructure.Persistence;

/// <summary>
/// REC-1 R2a.1: the one-row record of the Worker's last completed gallery
/// load, the same in both durable providers (MockFaceDatabase keeps a copy in
/// memory). Additive: a database from an earlier release gains the empty
/// table on the next start, and an empty table means "no completed load
/// recorded", which refuses camera templates until the Worker has loaded once.
/// Callers hold the provider's lock.
/// </summary>
internal static class GalleryScanStateStore
{
    private const string Schema = @"
CREATE TABLE IF NOT EXISTS GalleryScanState (
    Id INTEGER PRIMARY KEY,
    Fingerprint TEXT NOT NULL,
    FileCount INTEGER NOT NULL,
    TemplateCount INTEGER NOT NULL,
    CompletedUtc {TIME} NOT NULL);
";

    internal static readonly string SqliteSchema = Schema.Replace("{TIME}", "TEXT");

    internal static readonly string PostgreSqlSchema = Schema.Replace("{TIME}", "TIMESTAMPTZ");

    internal static GalleryScanState Normalize(GalleryScanState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return new GalleryScanState
        {
            Fingerprint = FaceTemplateSourceStore.Clip(state.Fingerprint, 128).ToUpperInvariant(),
            FileCount = Math.Max(0, state.FileCount),
            TemplateCount = Math.Max(0, state.TemplateCount),
            CompletedUtc = state.CompletedUtc.ToUniversalTime()
        };
    }

    internal static bool Save(DbConnection connection, GalleryScanState state, bool postgres)
    {
        var row = Normalize(state);
        if (row.Fingerprint.Length == 0)
            return false;

        using var cmd = ObservationAlertStore.Command(connection, null,
            "INSERT INTO GalleryScanState (Id,Fingerprint,FileCount,TemplateCount,CompletedUtc) " +
            "VALUES (1,@fingerprint,@files,@templates,@completed) " +
            "ON CONFLICT (Id) DO UPDATE SET Fingerprint=excluded.Fingerprint, FileCount=excluded.FileCount, " +
            "TemplateCount=excluded.TemplateCount, CompletedUtc=excluded.CompletedUtc;",
            ("fingerprint", row.Fingerprint), ("files", row.FileCount), ("templates", row.TemplateCount),
            ("completed", ObservationAlertStore.Time(row.CompletedUtc, postgres)));
        return cmd.ExecuteNonQuery() > 0;
    }

    internal static GalleryScanState? Get(DbConnection connection)
    {
        using var cmd = ObservationAlertStore.Command(connection, null,
            "SELECT Fingerprint,FileCount,TemplateCount,CompletedUtc FROM GalleryScanState WHERE Id=1;");
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return null;

        return new GalleryScanState
        {
            Fingerprint = reader.GetString(0),
            FileCount = Convert.ToInt32(reader.GetValue(1)),
            TemplateCount = Convert.ToInt32(reader.GetValue(2)),
            CompletedUtc = ObservationAlertStore.ReadTime(reader, 3).ToUniversalTime()
        };
    }
}
