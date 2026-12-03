using System.Security.Cryptography;
using CampusGuard.Core.Application.Incidents;
using CampusGuard.VisionWorker.Configuration;
using Microsoft.Extensions.Options;

namespace CampusGuard.VisionWorker.Incidents;

/// <summary>
/// Inspects incident evidence in the database-sibling folders used by the
/// VisionWorker, retention services and the Web console.
/// </summary>
public sealed class WorkerIncidentEvidenceFileStore : IIncidentEvidenceFileStore
{
    private readonly string _snapshotsPath;
    private readonly string _clipsPath;
    private readonly string _platesPath;

    public WorkerIncidentEvidenceFileStore(IOptions<RecognitionSettings> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string databasePath = settings.Value.DatabasePath;
        if (!Path.IsPathRooted(databasePath))
            databasePath = Path.Combine(AppContext.BaseDirectory, databasePath);

        string dataDirectory = Path.GetDirectoryName(databasePath) ?? AppContext.BaseDirectory;
        _snapshotsPath = Path.Combine(dataDirectory, "unknown");
        _clipsPath = Path.Combine(dataDirectory, "clips");
        _platesPath = Path.Combine(dataDirectory, "plates");
    }

    public IncidentEvidenceFileInspection Inspect(
        string storageArea,
        string fileName,
        bool includeHash = true)
    {
        if (!IncidentEvidencePolicy.IsSafeFile(storageArea, fileName))
            return Missing();

        string root = storageArea switch
        {
            IncidentEvidenceStorage.Snapshots => _snapshotsPath,
            IncidentEvidenceStorage.Clips => _clipsPath,
            IncidentEvidenceStorage.Plates => _platesPath,
            _ => ""
        };

        if (root.Length == 0)
            return Missing();

        string path = Path.Combine(root, fileName);
        if (!File.Exists(path))
            return Missing();

        try
        {
            var info = new FileInfo(path);
            string hash = "";

            if (includeHash)
            {
                using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            }

            return new IncidentEvidenceFileInspection(
                true,
                info.Length,
                hash,
                info.LastWriteTimeUtc);
        }
        catch
        {
            // Fail-soft: evidence can be concurrently written, moved by
            // retention, or briefly locked by antivirus scanning.
            return Missing();
        }
    }

    private static IncidentEvidenceFileInspection Missing() =>
        new(false, 0, "", null);
}
