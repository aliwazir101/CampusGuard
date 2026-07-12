using CampusGuard.Core.Domain.AI;
using CampusGuard.Core.Domain.Common;
using CampusGuard.VisionWorker.Configuration;
using Microsoft.Extensions.Options;

namespace CampusGuard.VisionWorker.Pipeline;

public enum FaceState
{
    Confirmed,
    Held,
    Unknown,
    LowQuality,
    DetectionOnly
}

public sealed record StabilizedFace(
    CoreFaceDetection Face,
    string Label,
    string Identity,
    string Category,
    double Similarity,
    FaceState State,
    bool FireKnownEvent,
    bool FireUnknownEvent);

public sealed record StabilizedFrame(
    long FrameNumber,
    StabilizedFace[] Faces,
    bool ShouldLog,
    string LogLabels);

/// <summary>
/// Per-camera recognition stabilization, restored from the
/// field-calibrated pre-migration worker (v7/v8.1):
///
///  - lightweight IoU face tracks with identity HOLD through momentary
///    dips (blur, off-angle) instead of flickering to Unknown;
///  - confirmed-Unknown: an Unknown event fires only after a face stays
///    unrecognized for UnknownConfirmSeconds - one bad frame is not an
///    intruder;
///  - duplicate-identity demotion: the same person cannot appear on two
///    faces in one frame - the weaker claim demotes to Unknown;
///  - per camera+person event cooldown, so the mediator/database see
///    discrete events instead of 15 rows per second;
///  - state-change logging (log when WHO is visible changes, plus a
///    heartbeat every 300 frames).
///
/// Thread-safe: consumers from the worker pool may call Apply for any
/// camera; state is locked per camera.
/// </summary>
public class RecognitionStabilizer
{
    private sealed class FaceTrack
    {
        public FaceRect Box = new(0, 0, 0, 0);
        public string? Identity;
        public string Category = PersonCategory.Normal;
        public double LastSimilarity;
        public DateTime FirstSeenUtc;
        public DateTime LastConfirmedUtc;
        public DateTime LastSeenUtc;
        public bool EverConfirmed;
        public bool UnknownEventSent;
    }

    private sealed class CameraState
    {
        public readonly object Sync = new();
        public readonly List<FaceTrack> Tracks = new();
        public readonly Dictionary<string, DateTime> LastEventUtc = new();
        public long FrameCount;
        public string? LastLogState;
    }

    private const string UnknownKey = "__unknown__";

    private readonly RecognitionSettings _settings;
    private readonly Dictionary<string, CameraState> _cameras = new(StringComparer.Ordinal);
    private readonly object _camerasSync = new();

    public RecognitionStabilizer(IOptions<RecognitionSettings> options)
    {
        _settings = options.Value;
    }

    public StabilizedFrame Apply(
        string cameraName,
        DateTime nowUtc,
        CoreFaceDetection[] faces,
        FaceMatch?[] matches,
        bool[] quality,
        bool recognitionActive)
    {
        CameraState state;

        lock (_camerasSync)
        {
            if (!_cameras.TryGetValue(cameraName, out state!))
            {
                state = new CameraState();
                _cameras[cameraName] = state;
            }
        }

        lock (state.Sync)
        {
            state.FrameCount++;

            // --- Associate detections with short-lived tracks (IoU) ---
            var assigned = new FaceTrack[faces.Length];
            var taken = new HashSet<FaceTrack>();

            for (int i = 0; i < faces.Length; i++)
            {
                FaceTrack? best = null;
                double bestIoU = 0.30; // minimum overlap to associate

                foreach (var candidate in state.Tracks)
                {
                    if (taken.Contains(candidate))
                        continue;

                    double iou = IoU(candidate.Box, faces[i].Box);

                    if (iou > bestIoU)
                    {
                        bestIoU = iou;
                        best = candidate;
                    }
                }

                if (best == null)
                {
                    best = new FaceTrack { FirstSeenUtc = nowUtc };
                    state.Tracks.Add(best);
                }

                taken.Add(best);
                best.Box = faces[i].Box;
                best.LastSeenUtc = nowUtc;
                assigned[i] = best;
            }

            state.Tracks.RemoveAll(t => (nowUtc - t.LastSeenUtc).TotalSeconds > 1.0);

            // --- Decide per face ---
            var results = new StabilizedFace[faces.Length];

            for (int i = 0; i < faces.Length; i++)
            {
                results[i] = Decide(
                    faces[i], assigned[i], matches[i], quality[i],
                    recognitionActive, nowUtc, state, cameraName);
            }

            DemoteDuplicateIdentities(results, assigned);

            // --- State-change logging key (identities, not scores) ---
            var identities = results
                .Select(r => r.Identity)
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToArray();

            string logState = identities.Length > 0
                ? string.Join("|", identities)
                : "-";

            bool shouldLog =
                logState != state.LastLogState ||
                state.FrameCount % 300 == 0;

            if (shouldLog)
                state.LastLogState = logState;

            string labels = results.Length > 0
                ? string.Join(", ", results.Select(r => r.Label))
                : "-";

            return new StabilizedFrame(state.FrameCount, results, shouldLog, labels);
        }
    }

    private StabilizedFace Decide(
        CoreFaceDetection face,
        FaceTrack track,
        FaceMatch? match,
        bool quality,
        bool recognitionActive,
        DateTime nowUtc,
        CameraState state,
        string cameraName)
    {
        if (!recognitionActive)
        {
            return new StabilizedFace(
                face, $"Face {face.Score:F2}", "Face",
                PersonCategory.Normal, face.Score,
                FaceState.DetectionOnly, false, false);
        }

        if (match is { IsMatch: true })
        {
            track.Identity = match.PersonName;
            track.Category = match.Category;
            track.LastSimilarity = match.Similarity;
            track.LastConfirmedUtc = nowUtc;
            track.EverConfirmed = true;

            bool fire = PassCooldown(state, cameraName, match.PersonName, nowUtc);

            var (label, _) = Describe(match.PersonName, match.Similarity, match.Category);

            return new StabilizedFace(
                face, label, match.PersonName, match.Category,
                match.Similarity, FaceState.Confirmed, fire, false);
        }

        if (track.Identity != null &&
            (nowUtc - track.LastConfirmedUtc).TotalSeconds <= _settings.IdentityHoldSeconds)
        {
            // Momentary dip (blur, off-angle): hold the confirmed
            // identity instead of flickering to Unknown.
            var (label, _) = Describe(track.Identity, track.LastSimilarity, track.Category);

            return new StabilizedFace(
                face, label, track.Identity, track.Category,
                track.LastSimilarity, FaceState.Held, false, false);
        }

        track.Identity = null;

        if (!quality)
        {
            return new StabilizedFace(
                face, "Low quality", "LowQuality",
                PersonCategory.Normal, 0,
                FaceState.LowQuality, false, false);
        }

        double similarity = match?.Similarity ?? 0;

        bool fireUnknown = false;

        // Unknown events only for faces that stayed unrecognized for a
        // while - a single bad frame is not an intruder - and only past
        // the per-camera Unknown cooldown.
        if (!track.EverConfirmed &&
            !track.UnknownEventSent &&
            (nowUtc - track.FirstSeenUtc).TotalSeconds >= _settings.UnknownConfirmSeconds &&
            PassCooldown(state, cameraName, UnknownKey, nowUtc))
        {
            track.UnknownEventSent = true;
            fireUnknown = true;
        }

        string unknownLabel = match == null
            ? "Unknown"
            : $"Unknown {similarity:F2}";

        return new StabilizedFace(
            face, unknownLabel, "Unknown", PersonCategory.Normal,
            similarity, FaceState.Unknown, false, fireUnknown);
    }

    private bool PassCooldown(
        CameraState state, string cameraName, string key, DateTime nowUtc)
    {
        string full = cameraName + "|" + key;

        if (state.LastEventUtc.TryGetValue(full, out var last) &&
            (nowUtc - last).TotalSeconds < _settings.EventCooldownSeconds)
        {
            return false;
        }

        state.LastEventUtc[full] = nowUtc;
        return true;
    }

    private static void DemoteDuplicateIdentities(
        StabilizedFace[] results, FaceTrack[] assigned)
    {
        for (int i = 0; i < results.Length; i++)
        {
            string identity = results[i].Identity;

            if (identity is "Unknown" or "LowQuality" or "Face")
                continue;

            for (int j = i + 1; j < results.Length; j++)
            {
                if (!string.Equals(results[j].Identity, identity, StringComparison.Ordinal))
                    continue;

                // A person cannot be in two places in one frame: keep the
                // strongest claim, demote the other (its hold breaks too).
                int weaker =
                    assigned[i].LastSimilarity >= assigned[j].LastSimilarity ? j : i;

                results[weaker] = results[weaker] with
                {
                    Label = $"Unknown {assigned[weaker].LastSimilarity:F2}",
                    Identity = "Unknown",
                    Category = PersonCategory.Normal,
                    State = FaceState.Unknown,
                    FireKnownEvent = false
                };

                assigned[weaker].Identity = null;
            }
        }
    }

    private static (string Label, string Category) Describe(
        string name, double similarity, string category)
    {
        return category switch
        {
            PersonCategory.Blacklist => ($"{name} [BLACKLIST] {similarity:F2}", category),
            PersonCategory.Vip => ($"{name} [VIP] {similarity:F2}", category),
            _ => ($"{name} {similarity:F2}", category)
        };
    }

    private static double IoU(FaceRect a, FaceRect b)
    {
        int x1 = Math.Max(a.X, b.X);
        int y1 = Math.Max(a.Y, b.Y);
        int x2 = Math.Min(a.X + a.Width, b.X + b.Width);
        int y2 = Math.Min(a.Y + a.Height, b.Y + b.Height);

        double inter = Math.Max(0, x2 - x1) * (double)Math.Max(0, y2 - y1);

        if (inter <= 0)
            return 0;

        double union = (double)a.Width * a.Height + (double)b.Width * b.Height - inter;

        return union <= 0 ? 0 : inter / union;
    }
}
