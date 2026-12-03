using System.Security.Cryptography;
using CampusGuard.Core.Application.Incidents;
using CampusGuard.Web.Configuration;
using Microsoft.Extensions.Options;

namespace CampusGuard.Web.Services;

public sealed class IncidentEvidenceFileStore : IIncidentEvidenceFileStore
{
    private readonly DashboardSettings _settings;

    public IncidentEvidenceFileStore(IOptions<DashboardSettings> settings) => _settings = settings.Value;

    public IncidentEvidenceFileInspection Inspect(string storageArea, string fileName, bool includeHash = true)
    {
        if (!IncidentEvidencePolicy.IsSafeFile(storageArea, fileName))
            return new(false, 0, "", null);

        string root = storageArea switch
        {
            IncidentEvidenceStorage.Snapshots => _settings.ResolveSnapshotsPath(),
            IncidentEvidenceStorage.Clips => _settings.ResolveClipsPath(),
            IncidentEvidenceStorage.Plates => _settings.ResolvePlatesPath(),
            _ => ""
        };
        if (root.Length == 0) return new(false, 0, "", null);

        string path = Path.Combine(root, fileName);
        if (!File.Exists(path)) return new(false, 0, "", null);

        try
        {
            var info = new FileInfo(path);
            string hash = "";
            if (includeHash)
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            }
            return new(true, info.Length, hash, info.LastWriteTimeUtc);
        }
        catch
        {
            return new(false, 0, "", null);
        }
    }
}
