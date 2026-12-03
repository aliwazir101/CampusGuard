namespace CampusGuard.VisionWorker.Pipeline;

/// <summary>
/// Per-camera rate gate for U20.1.1 detector-crop shadow diagnostics. The
/// gate is independent from the operational PlateEventGate and therefore
/// cannot consume, delay or release an ANPR event.
/// </summary>
public sealed class AnprShadowCropDiagnosticGate
{
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTime> _lastByCamera =
        new(StringComparer.OrdinalIgnoreCase);

    // Read-only preparation hint. TryPass still makes the actual decision.
    public bool CanPass(string camera, DateTime utcNow, double intervalSeconds)
    {
        camera = string.IsNullOrWhiteSpace(camera) ? "unknown" : camera.Trim();
        lock (_gate)
            return intervalSeconds <= 0 || !_lastByCamera.TryGetValue(camera, out var last) ||
                utcNow < last || (utcNow - last).TotalSeconds >= intervalSeconds;
    }

    public bool TryPass(string camera, DateTime utcNow, double intervalSeconds)
    {
        camera = string.IsNullOrWhiteSpace(camera) ? "unknown" : camera.Trim();
        intervalSeconds = Math.Max(0, intervalSeconds);

        lock (_gate)
        {
            if (intervalSeconds <= 0)
            {
                _lastByCamera[camera] = utcNow;
                return true;
            }

            if (!_lastByCamera.TryGetValue(camera, out DateTime last) ||
                utcNow < last ||
                (utcNow - last).TotalSeconds >= intervalSeconds)
            {
                _lastByCamera[camera] = utcNow;
                return true;
            }

            return false;
        }
    }

    public void Reset(string camera)
    {
        if (string.IsNullOrWhiteSpace(camera))
            return;

        lock (_gate)
            _lastByCamera.Remove(camera.Trim());
    }
}
