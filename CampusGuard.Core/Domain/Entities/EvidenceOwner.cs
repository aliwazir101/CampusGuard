namespace CampusGuard.Core.Domain.Entities;

/// <summary>
/// SEC-1 3b: a database record that refers to an evidence file by name, so an
/// evidence download can be checked against the record's camera and person.
/// </summary>
public sealed record EvidenceOwner(string Kind, int RecordId, string CameraId, int? PersonId);

public static class EvidenceOwnerKinds
{
    /// <summary>AccessLogs.SnapshotFile or AccessLogs.ClipFile (camera OR person scope).</summary>
    public const string AccessLog = "AccessLog";

    /// <summary>UnknownPersons.BestSnapshotFile (camera scope).</summary>
    public const string UnknownPerson = "UnknownPerson";

    /// <summary>PlateEvents.CropFile or PlateEvents.ClipFile (camera scope).</summary>
    public const string PlateEvent = "PlateEvent";
}
