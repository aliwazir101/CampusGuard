using CampusGuard.VisionWorker.Configuration;
using Microsoft.Extensions.Logging;

namespace CampusGuard.VisionWorker.HostedServices;

/// <summary>
/// TRIAL-1: CameraSettings:SeedCameraTable = false keeps an empty Cameras table
/// empty. Neither the MultiCamera list nor the legacy single camera is written or
/// opened, also when the registry cannot be read at start. A camera added on the
/// dashboard's Cameras page is picked up by the 3-second registry refresh as usual.
/// </summary>
public partial class CameraWorker
{
    private bool CameraSeedingDisabled(bool logSource)
    {
        if (_settings.SeedCameraTable)
            return false;

        if (logSource)
        {
            _logger.LogInformation(
                "Camera seeding is off (CameraSettings:SeedCameraTable = false): the camera list stays empty until a camera is added on the dashboard's Cameras page.");
        }

        _lastCameraRegistrySnapshot = new List<CameraConfig>();
        return true;
    }
}
