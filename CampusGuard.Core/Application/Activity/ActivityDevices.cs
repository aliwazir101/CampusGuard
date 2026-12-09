using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Core.Application.Activity;

/// <summary>What kind of device produced a record.</summary>
public enum ActivityDeviceKind
{
    /// <summary>A camera that only watches (face observations).</summary>
    Camera,

    /// <summary>A camera with the FaceAccess role: a face terminal at a door or gate.</summary>
    FaceTerminal,

    /// <summary>A plate reader. Every plate event has this kind.</summary>
    Anpr,

    /// <summary>A card or tag reader (its id contains "rfid").</summary>
    CardReader,

    /// <summary>Any other source of a record: a controller, a barrier, an unregistered device.</summary>
    AccessDevice
}

/// <summary>
/// UI-2: the one place that says what kind of device a source id is and how
/// its name is shown. Moved out of <c>GetAccessEventsQuery</c> (its private
/// <c>DeriveFaceSource</c> and <c>DisplayName</c>), which now calls this; the
/// All activity page and its query use the same rules.
/// <para>
/// Reader ids from the RFID path contain "rfid" (checked first, as before);
/// a registered camera with the FaceAccess role is a face terminal, one with
/// the Anpr role is a plate reader, any other registered camera is a camera;
/// everything else is a generic access device. Physical readers will bring a
/// real credential type later: deriving is the honest minimum until then.
/// </para>
/// </summary>
public static class ActivityDevices
{
    /// <summary>The name shown when a record has no source id.</summary>
    public const string UnnamedDevice = "Access Point";

    public static ActivityDeviceKind Kind(string? sourceId, IEnumerable<CameraDevice> cameras)
    {
        string id = sourceId ?? "";

        if (id.Contains("rfid", StringComparison.OrdinalIgnoreCase))
            return ActivityDeviceKind.CardReader;

        var camera = cameras.FirstOrDefault(c =>
            string.Equals(c.Name, id, StringComparison.OrdinalIgnoreCase));

        if (camera == null)
            return ActivityDeviceKind.AccessDevice;

        if (string.Equals(camera.OperationalPurpose, CameraOperationalPurpose.FaceAccess, StringComparison.OrdinalIgnoreCase))
            return ActivityDeviceKind.FaceTerminal;

        if (string.Equals(camera.OperationalPurpose, CameraOperationalPurpose.Anpr, StringComparison.OrdinalIgnoreCase))
            return ActivityDeviceKind.Anpr;

        return ActivityDeviceKind.Camera;
    }

    /// <summary>
    /// The device's name without the "[Group: ... | Bldg: ...]" metadata that
    /// camera names can carry.
    /// </summary>
    public static string DisplayName(string? sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId)) return UnnamedDevice;
        int metaStart = sourceId.IndexOf(" [", StringComparison.Ordinal);
        var value = metaStart > 0 ? sourceId[..metaStart].Trim() : sourceId.Trim();
        return string.IsNullOrWhiteSpace(value) ? UnnamedDevice : value;
    }

    /// <summary>
    /// The Entry/Exit page's source label for a formal access transaction:
    /// "RFID Card", "Face Access" or "Access Device" (its three values since
    /// before UI-2; a plain camera or plate reader there is an access device).
    /// </summary>
    public static string AccessSourceLabel(ActivityDeviceKind kind) => kind switch
    {
        ActivityDeviceKind.CardReader => "RFID Card",
        ActivityDeviceKind.FaceTerminal => "Face Access",
        _ => "Access Device"
    };

    /// <summary>
    /// The kinds of record one registered camera can produce: its own kind
    /// when its face pipeline runs (Purpose Face or Both), and Anpr when its
    /// plate pipeline runs (Purpose Plate or Both). The device chips of the
    /// All activity page use it to tell "none connected yet".
    /// </summary>
    public static IReadOnlySet<ActivityDeviceKind> KindsOf(CameraDevice camera, IEnumerable<CameraDevice> cameras)
    {
        var kinds = new HashSet<ActivityDeviceKind>();
        string purpose = camera.Purpose ?? "";
        bool plates = purpose.Contains("Plate", StringComparison.OrdinalIgnoreCase) ||
                      purpose.Contains("Both", StringComparison.OrdinalIgnoreCase);
        bool faces = !purpose.Equals("Plate", StringComparison.OrdinalIgnoreCase);

        if (faces) kinds.Add(Kind(camera.Name, cameras));
        if (plates) kinds.Add(ActivityDeviceKind.Anpr);
        return kinds;
    }
}
