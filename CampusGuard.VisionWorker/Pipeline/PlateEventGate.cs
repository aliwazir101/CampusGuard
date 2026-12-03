using System.Collections.Concurrent;

namespace CampusGuard.VisionWorker.Pipeline;

/// <summary>
/// R1: plate event gating. The old cooldown was keyed by CAMERA alone, so
/// a second, different car arriving within the window was dropped
/// entirely. This gate keys the real cooldown by (camera, plate text) and
/// keeps only a short per-camera floor to absorb same-frame-burst rereads:
///
///   - same plate at the same camera: blocked for CooldownSeconds;
///   - a DIFFERENT plate at the same camera: allowed once the small
///     per-camera floor (FloorSeconds) has passed;
///   - other cameras are independent.
///
/// Entries are pruned opportunistically so the dictionary stays bounded on
/// a long-running worker.
/// </summary>
public sealed class PlateEventGate
{
    private readonly ConcurrentDictionary<string, DateTime> _lastByCameraPlate =
        new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTime> _lastByCamera =
        new(StringComparer.Ordinal);

    private long _opsSincePrune;

    public void Reset(string scope)
    {
        _lastByCamera.TryRemove(scope, out _);
        foreach (string key in _lastByCameraPlate.Keys)
            if (key.StartsWith(scope + "|", StringComparison.Ordinal))
                _lastByCameraPlate.TryRemove(key, out _);
    }

    public bool Pass(
        string cameraName,
        string plateText,
        DateTime nowUtc,
        double cooldownSeconds,
        double floorSeconds,
        bool commit = true)
    {
        string plateKey = cameraName + "|" + plateText;

        if (_lastByCameraPlate.TryGetValue(plateKey, out var lastPlate) &&
            (nowUtc - lastPlate).TotalSeconds < cooldownSeconds)
        {
            return false;
        }

        if (floorSeconds > 0 &&
            _lastByCamera.TryGetValue(cameraName, out var lastCamera) &&
            (nowUtc - lastCamera).TotalSeconds < floorSeconds)
        {
            return false;
        }

        if (!commit) return true;
        Commit(cameraName, plateText, nowUtc);

        if (Interlocked.Increment(ref _opsSincePrune) % 256 == 0)
            Prune(nowUtc, cooldownSeconds);

        return true;
    }

    public void Commit(string scope, string plate, DateTime observedUtc)
    {
        // Historical acknowledgements cannot rewind a more recent floor.
        _lastByCameraPlate.AddOrUpdate(scope + "|" + plate, observedUtc, (_, prior) => prior > observedUtc ? prior : observedUtc);
        _lastByCamera.AddOrUpdate(scope, observedUtc, (_, prior) => prior > observedUtc ? prior : observedUtc);
    }

    private void Prune(DateTime nowUtc, double cooldownSeconds)
    {
        double keepSeconds = Math.Max(cooldownSeconds * 4, 300);

        foreach (var pair in _lastByCameraPlate)
        {
            if ((nowUtc - pair.Value).TotalSeconds > keepSeconds)
                _lastByCameraPlate.TryRemove(pair.Key, out _);
        }
    }
}
