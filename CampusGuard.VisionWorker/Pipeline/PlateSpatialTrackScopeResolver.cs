using System.Collections.Concurrent;

namespace CampusGuard.VisionWorker.Pipeline;

/// <summary>
/// U20.5: assigns a short-lived spatial identity to each visible plate on a
/// camera. Promotion, glyph consensus and canonical tracking can therefore
/// remain isolated when the detector alternates between two plates in the
/// same frame sequence.
/// </summary>
public sealed class PlateSpatialTrackScopeResolver(string scopeNamespace = "")
{
    private readonly ConcurrentDictionary<string, CameraTracks> _cameras =
        new(StringComparer.OrdinalIgnoreCase);

    public PlateSpatialTrackScope Resolve(
        string cameraName,
        int x,
        int y,
        int width,
        int height,
        int frameWidth,
        int frameHeight,
        DateTime nowUtc,
        bool previewOnly = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cameraName);
        frameWidth = Math.Max(1, frameWidth);
        frameHeight = Math.Max(1, frameHeight);
        width = Math.Max(1, width);
        height = Math.Max(1, height);

        double centerX = Math.Clamp((x + width / 2.0) / frameWidth, 0, 1);
        double centerY = Math.Clamp((y + height / 2.0) / frameHeight, 0, 1);
        double widthRatio = Math.Clamp(width / (double)frameWidth, 0.001, 1);
        double heightRatio = Math.Clamp(height / (double)frameHeight, 0.001, 1);

        CameraTracks state = previewOnly
            ? (_cameras.TryGetValue(cameraName, out var existing) ? existing : new CameraTracks())
            : _cameras.GetOrAdd(cameraName, static _ => new CameraTracks());

        lock (state.Sync)
        {
            if (!previewOnly)
            {
                state.MissingSinceUtc = null;
                PruneStale(state, nowUtc, staleSeconds: 8);
            }

            SpatialTrack? match = state.Tracks
                .Where(track => track.LastSeenUtc >= nowUtc.AddSeconds(-8))
                .Select(track => new
                {
                    Track = track,
                    Score = MatchScore(
                        track,
                        centerX,
                        centerY,
                        widthRatio,
                        heightRatio)
                })
                .Where(item => item.Score.HasValue)
                .OrderBy(item => item.Score!.Value)
                .ThenByDescending(item => item.Track.LastSeenUtc)
                .Select(item => item.Track)
                .FirstOrDefault();

            bool isNew = match == null;
            if (match == null)
            {
                match = new SpatialTrack(
                    previewOnly ? checked(state.NextTrackId + 1) : checked(++state.NextTrackId),
                    centerX,
                    centerY,
                    widthRatio,
                    heightRatio,
                    nowUtc);
                if (!previewOnly) state.Tracks.Add(match);
            }
            else if (!previewOnly)
            {
                // A small amount of smoothing prevents one noisy detector box
                // from moving the spatial identity to a neighbouring vehicle.
                match.CenterX = Blend(match.CenterX, centerX, 0.65);
                match.CenterY = Blend(match.CenterY, centerY, 0.65);
                match.WidthRatio = Blend(match.WidthRatio, widthRatio, 0.65);
                match.HeightRatio = Blend(match.HeightRatio, heightRatio, 0.65);
                match.LastSeenUtc = nowUtc;
            }

            string scopeKey = ScopedKey(cameraName, match.TrackId);
            return new PlateSpatialTrackScope(
                scopeKey,
                match.TrackId,
                centerX,
                centerY,
                widthRatio,
                heightRatio,
                isNew);
        }
    }

    public IReadOnlyList<string> ObservePresence(string cameraName)
    {
        if (!_cameras.TryGetValue(cameraName, out CameraTracks? state))
            return Array.Empty<string>();

        lock (state.Sync)
        {
            state.MissingSinceUtc = null;
            return state.Tracks
                .Select(track => ScopedKey(cameraName, track.TrackId))
                .ToArray();
        }
    }

    /// <summary>
    /// Returns every scope that has conclusively left the scene. The caller
    /// uses those keys to clear promotion/glyph/canonical state independently.
    /// </summary>
    public IReadOnlyList<string> ObserveNoPlate(
        string cameraName,
        DateTime nowUtc,
        double leaveSeconds)
    {
        if (!_cameras.TryGetValue(cameraName, out CameraTracks? state))
            return Array.Empty<string>();

        leaveSeconds = Math.Max(1, leaveSeconds);
        lock (state.Sync)
        {
            state.MissingSinceUtc ??= nowUtc;
            if ((nowUtc - state.MissingSinceUtc.Value).TotalSeconds < leaveSeconds)
                return Array.Empty<string>();

            string[] removed = state.Tracks
                .Select(track => ScopedKey(cameraName, track.TrackId))
                .ToArray();
            state.Tracks.Clear();
            state.MissingSinceUtc = null;
            return removed;
        }
    }

    private string ScopedKey(string camera, int id) =>
        scopeNamespace.Length == 0 ? BuildScopeKey(camera, id) : $"{scopeNamespace}|{BuildScopeKey(camera, id)}";

    // Resolve prunes before association. Retire all dependent histories together.
    public IReadOnlyList<string> DrainRetiredScopes(string camera)
    {
        if (!_cameras.TryGetValue(camera, out var state)) return Array.Empty<string>();
        lock (state.Sync)
        {
            var retired = state.Retired.Select(id => ScopedKey(camera, id)).ToArray();
            state.Retired.Clear();
            return retired;
        }
    }

    public static string BuildScopeKey(string cameraName, int trackId) =>
        $"{cameraName}|anpr-spatial-track:{Math.Max(1, trackId)}";

    private static double? MatchScore(
        SpatialTrack track,
        double centerX,
        double centerY,
        double widthRatio,
        double heightRatio)
    {
        double dx = centerX - track.CenterX;
        double dy = centerY - track.CenterY;
        double distance = Math.Sqrt(dx * dx + dy * dy);

        double widthScale = Ratio(widthRatio, track.WidthRatio);
        double heightScale = Ratio(heightRatio, track.HeightRatio);
        if (widthScale > 2.20 || heightScale > 2.20)
            return null;

        double plateDiagonal = Math.Sqrt(
            Math.Pow(Math.Max(widthRatio, track.WidthRatio), 2) +
            Math.Pow(Math.Max(heightRatio, track.HeightRatio), 2));
        double maximumDistance = Math.Clamp(
            plateDiagonal * 1.35,
            0.055,
            0.18);
        if (distance > maximumDistance)
            return null;

        double sizePenalty = Math.Abs(Math.Log(widthScale)) +
            Math.Abs(Math.Log(heightScale));
        return distance + sizePenalty * 0.025;
    }

    private static double Ratio(double left, double right)
    {
        double smaller = Math.Max(0.0001, Math.Min(left, right));
        double larger = Math.Max(left, right);
        return larger / smaller;
    }

    private static double Blend(double previous, double current, double currentWeight) =>
        previous * (1 - currentWeight) + current * currentWeight;

    private static void PruneStale(
        CameraTracks state,
        DateTime nowUtc,
        double staleSeconds)
    {
        DateTime cutoff = nowUtc.AddSeconds(-Math.Max(2, staleSeconds));
        state.Retired.AddRange(state.Tracks.Where(track => track.LastSeenUtc < cutoff).Select(track => track.TrackId));
        state.Tracks.RemoveAll(track => track.LastSeenUtc < cutoff);
    }

    private sealed class CameraTracks
    {
        public object Sync { get; } = new();
        public List<SpatialTrack> Tracks { get; } = new();
        public List<int> Retired { get; } = new();
        public int NextTrackId { get; set; }
        public DateTime? MissingSinceUtc { get; set; }
    }

    private sealed class SpatialTrack
    {
        public SpatialTrack(
            int trackId,
            double centerX,
            double centerY,
            double widthRatio,
            double heightRatio,
            DateTime lastSeenUtc)
        {
            TrackId = trackId;
            CenterX = centerX;
            CenterY = centerY;
            WidthRatio = widthRatio;
            HeightRatio = heightRatio;
            LastSeenUtc = lastSeenUtc;
        }

        public int TrackId { get; }
        public double CenterX { get; set; }
        public double CenterY { get; set; }
        public double WidthRatio { get; set; }
        public double HeightRatio { get; set; }
        public DateTime LastSeenUtc { get; set; }
    }
}

public sealed record PlateSpatialTrackScope(
    string ScopeKey,
    int TrackId,
    double CenterX,
    double CenterY,
    double WidthRatio,
    double HeightRatio,
    bool IsNewTrack);
