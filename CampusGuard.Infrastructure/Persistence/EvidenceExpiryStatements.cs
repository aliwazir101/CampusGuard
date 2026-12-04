using CampusGuard.Core.Application.Incidents;

namespace CampusGuard.Infrastructure.Persistence;

// SEC-1 retention (D10): the pointer updates IFaceDatabase.MarkEvidenceExpired
// runs once the sweep has deleted evidence files, shared by the SQLite and
// PostgreSQL databases (both accept '@' parameters). Rows are kept; the first
// expiry time stays (COALESCE) when a row loses a second file later.
internal static class EvidenceExpiryStatements
{
    internal const int ChunkSize = 200;
    internal const string ExpiredCropStatus = "Expired";

    private static readonly string[] Snapshots =
    {
        "UPDATE AccessLogs SET SnapshotFile = NULL, EvidenceExpiredUtc = COALESCE(EvidenceExpiredUtc, @expired) WHERE SnapshotFile IN ({files});",
        "UPDATE UnknownPersons SET BestSnapshotFile = '', EvidenceExpiredUtc = COALESCE(EvidenceExpiredUtc, @expired) WHERE BestSnapshotFile IN ({files});"
    };

    private static readonly string[] Clips =
    {
        "UPDATE AccessLogs SET ClipFile = NULL, EvidenceExpiredUtc = COALESCE(EvidenceExpiredUtc, @expired) WHERE ClipFile IN ({files});",
        "UPDATE PlateEvents SET ClipFile = NULL, EvidenceExpiredUtc = COALESCE(EvidenceExpiredUtc, @expired) WHERE ClipFile IN ({files});"
    };

    private static readonly string[] Plates =
    {
        "UPDATE PlateEvents SET CropFile = NULL, CropStatus = '" + ExpiredCropStatus + "', EvidenceExpiredUtc = COALESCE(EvidenceExpiredUtc, @expired) WHERE CropFile IN ({files});"
    };

    internal static string[] For(string? storageArea)
    {
        if (string.Equals(storageArea, IncidentEvidenceStorage.Snapshots, StringComparison.OrdinalIgnoreCase)) return Snapshots;
        if (string.Equals(storageArea, IncidentEvidenceStorage.Clips, StringComparison.OrdinalIgnoreCase)) return Clips;
        if (string.Equals(storageArea, IncidentEvidenceStorage.Plates, StringComparison.OrdinalIgnoreCase)) return Plates;
        return Array.Empty<string>();
    }

    // Bare file names only: anything with a directory part is ignored.
    internal static List<string> Names(IEnumerable<string> fileNames) => fileNames
        .Where(n => !string.IsNullOrWhiteSpace(n) && string.Equals(Path.GetFileName(n), n, StringComparison.Ordinal))
        .Distinct(StringComparer.Ordinal)
        .ToList();

    internal static string Placeholders(int count) =>
        string.Join(", ", Enumerable.Range(0, count).Select(i => "@f" + i));
}
