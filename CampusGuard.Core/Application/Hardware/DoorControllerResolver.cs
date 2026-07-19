using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Core.Application.Hardware;

/// <summary>
/// Resolves the physical door-controller id mapped to an access device,
/// given the current camera/device list. Pure (no database, no hardware)
/// so it can be unit-tested directly.
///
/// Two mapping paths, in order:
///   1. OWN ROW - a device row whose Name equals the access device
///      (a face terminal or a camera with its own relay) carries its
///      controller directly in DoorControllerId.
///   2. ACCESS-POINT ROW - reader ids (e.g. Rfid_Gate_1) are not camera
///      rows; the WATCHER camera configured with
///      AssociatedAccessPointId == reader id carries the door controller
///      for that access point. If several watchers name DIFFERENT
///      controllers the mapping is ambiguous and resolves to null -
///      never guess which relay to fire.
///
/// Returns null when nothing is mapped. There is intentionally NO
/// "Door_{CameraId}" convention fallback.
/// </summary>
public static class DoorControllerResolver
{
    public static string? Resolve(IEnumerable<CameraDevice> devices, string accessDeviceName)
    {
        if (string.IsNullOrWhiteSpace(accessDeviceName) || devices is null)
            return null;

        var list = devices as IList<CameraDevice> ?? devices.ToList();

        // 1. Own device row.
        var own = list.FirstOrDefault(c =>
            string.Equals(c.Name, accessDeviceName, StringComparison.OrdinalIgnoreCase));

        if (own is not null && !string.IsNullOrWhiteSpace(own.DoorControllerId))
            return own.DoorControllerId;

        // 2. Access-point mapping via watcher camera(s).
        var viaWatchers = list
            .Where(c =>
                string.Equals(c.AssociatedAccessPointId, accessDeviceName,
                    StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(c.DoorControllerId))
            .Select(c => c.DoorControllerId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return viaWatchers.Count == 1 ? viaWatchers[0] : null;
    }
}
