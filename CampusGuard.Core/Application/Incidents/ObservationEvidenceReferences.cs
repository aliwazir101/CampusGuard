using CampusGuard.Core.Application.Unknowns;
using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Core.Application.Incidents;

public sealed record ObservationEvidenceReference(string EvidenceType, string StorageArea, string FileName, string DisplayName);

/// <summary>Exact event references and the existing optional Unknown full-frame pairing.</summary>
public static class ObservationEvidenceReferences
{
    public static IEnumerable<ObservationEvidenceReference> For(AccessLog log)
    {
        if (IncidentEvidencePolicy.IsSafeFile(IncidentEvidenceStorage.Snapshots, log.SnapshotFile))
        {
            yield return new(IncidentEvidenceTypes.Snapshot, IncidentEvidenceStorage.Snapshots, log.SnapshotFile!, $"Camera snapshot · observation #{log.Id}");
            string? full = UnknownEvidenceFiles.GetFullFrameFileName(log.SnapshotFile);
            if (IncidentEvidencePolicy.IsSafeFile(IncidentEvidenceStorage.Snapshots, full))
                yield return new(IncidentEvidenceTypes.Snapshot, IncidentEvidenceStorage.Snapshots, full!, $"Camera context · observation #{log.Id}");
        }
        if (IncidentEvidencePolicy.IsSafeFile(IncidentEvidenceStorage.Clips, log.ClipFile))
            yield return new(IncidentEvidenceTypes.Clip, IncidentEvidenceStorage.Clips, log.ClipFile!, $"Evidence clip · observation #{log.Id}");
    }
}
