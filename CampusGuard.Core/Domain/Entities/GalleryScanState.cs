namespace CampusGuard.Core.Domain.Entities;

/// <summary>
/// REC-1 R2a.1: what the Worker's face gallery saw at the end of its last
/// completed load. One row. The fingerprint covers every Enroll file the load
/// scanned (with its SHA-256) and every cached template row it left behind
/// (GalleryScanFingerprint). The dashboard recomputes the same fingerprint
/// from the folder and the database: only an exact match means the cached
/// templates are complete screening data for the Enroll folder as it is now.
/// </summary>
public class GalleryScanState
{
    public string Fingerprint { get; set; } = string.Empty;
    public int FileCount { get; set; }
    public int TemplateCount { get; set; }
    public DateTime CompletedUtc { get; set; }
}
