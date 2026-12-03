using System.Security.Cryptography;
using CampusGuard.Core.Application.Incidents;
using CampusGuard.VisionWorker.Configuration;
using CampusGuard.VisionWorker.Incidents;
using Microsoft.Extensions.Options;

namespace CampusGuard.Tests;

public sealed class WorkerIncidentEvidenceFileStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        $"CampusGuard-WorkerEvidence-{Guid.NewGuid():N}");

    [Theory]
    [InlineData(IncidentEvidenceStorage.Snapshots, "unknown", "match_Gate_20260727_130000_Test.jpg")]
    [InlineData(IncidentEvidenceStorage.Clips, "clips", "Gate_20260727_130000_blacklist.mp4")]
    [InlineData(IncidentEvidenceStorage.Plates, "plates", "plate_Gate_20260727_130000_ABC123.jpg")]
    public void Inspect_UsesDatabaseSiblingEvidenceFolders(
        string storageArea,
        string folder,
        string fileName)
    {
        string dataDirectory = Path.Combine(_root, "Data");
        string evidenceDirectory = Path.Combine(dataDirectory, folder);
        Directory.CreateDirectory(evidenceDirectory);

        byte[] content = "verified incident evidence"u8.ToArray();
        File.WriteAllBytes(Path.Combine(evidenceDirectory, fileName), content);

        var store = CreateStore(Path.Combine(dataDirectory, "facerec.db"));
        IncidentEvidenceFileInspection result = store.Inspect(storageArea, fileName);

        Assert.True(result.Exists);
        Assert.Equal(content.Length, result.SizeBytes);
        Assert.Equal(
            Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant(),
            result.Sha256);
        Assert.NotNull(result.LastWriteUtc);
    }

    [Fact]
    public void Inspect_RejectsUnsafeOrUnknownPaths()
    {
        var store = CreateStore(Path.Combine(_root, "Data", "facerec.db"));

        Assert.False(store.Inspect(IncidentEvidenceStorage.Snapshots, "../secret.jpg").Exists);
        Assert.False(store.Inspect(IncidentEvidenceStorage.Snapshots, @"folder\match_Gate_Test.jpg").Exists);
        Assert.False(store.Inspect("Other", "match_Gate_Test.jpg").Exists);
    }

    private static WorkerIncidentEvidenceFileStore CreateStore(string databasePath) =>
        new(Options.Create(new RecognitionSettings { DatabasePath = databasePath }));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // Cleanup must not hide the assertion result if Windows briefly
            // holds a newly created file through antivirus scanning.
        }
    }
}
