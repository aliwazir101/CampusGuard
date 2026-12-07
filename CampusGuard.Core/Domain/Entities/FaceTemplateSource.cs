namespace CampusGuard.Core.Domain.Entities;

/// <summary>Where a face template (one image in a person's Enroll folder) came from.</summary>
public static class FaceTemplateOrigins
{
    /// <summary>An uploaded enrollment photo.</summary>
    public const string Photo = "Photo";

    /// <summary>A face taken from a camera event (REC-1 R2).</summary>
    public const string Camera = "Camera";
}

/// <summary>The kind of event a camera template was taken from.</summary>
public static class FaceTemplateSourceKinds
{
    /// <summary>A Camera Matches row (AccessLogs.Id).</summary>
    public const string AccessLog = "AccessLog";

    /// <summary>An Unknown Persons row (UnknownPersons.Id).</summary>
    public const string Unknown = "Unknown";
}

/// <summary>
/// REC-1 R2: who added a face template, when and from where. One row per
/// template FILE (SourceKey + FileSha256 are the same keys the embedding cache
/// uses). The FaceEmbeddings rows are a cache the Worker rewrites and prunes;
/// this table is the record and is never rewritten by a gallery load. A
/// removed template keeps its row (RemovedUtc set). PersonId is a soft
/// reference: the history survives a deleted person. A template file with no
/// row was added before this table existed: its origin is not recorded.
/// </summary>
public class FaceTemplateSource
{
    public int Id { get; set; }
    public int PersonId { get; set; }

    /// <summary>EnrollmentFolderIdentity.StableSourceKey (person-XXXXXXXX/file name).</summary>
    public string SourceKey { get; set; } = "";

    /// <summary>SHA-256 (upper-case hex) of the template file's bytes.</summary>
    public string FileSha256 { get; set; } = "";

    /// <summary><see cref="FaceTemplateOrigins"/>.</summary>
    public string Origin { get; set; } = FaceTemplateOrigins.Photo;

    /// <summary>Cameras.Id when the camera name still resolved at the time; else null.</summary>
    public int? CameraId { get; set; }

    /// <summary>The camera NAME the event stored (events store names, not ids).</summary>
    public string CameraName { get; set; } = "";

    /// <summary><see cref="FaceTemplateSourceKinds"/>; empty for a photo.</summary>
    public string SourceEventKind { get; set; } = "";

    public int? SourceEventId { get; set; }

    /// <summary>CameraTemplateQuality score 0..100 at the time it was added.</summary>
    public double? QualityScore { get; set; }

    public int? FaceSizePx { get; set; }
    public double? Sharpness { get; set; }
    public double? DetectionScore { get; set; }

    public string AddedBy { get; set; } = "";
    public DateTime AddedUtc { get; set; } = DateTime.UtcNow;

    public DateTime? RemovedUtc { get; set; }
    public string RemovedBy { get; set; } = "";
    public string RemovedReason { get; set; } = "";

    public bool IsRemoved => RemovedUtc != null;
}
