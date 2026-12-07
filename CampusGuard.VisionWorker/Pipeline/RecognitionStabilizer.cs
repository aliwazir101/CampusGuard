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
    DetectionOnly,
    RecognitionUnavailable,
    CoverageReview
}

public sealed record StabilizedFace(
    CoreFaceDetection Face,
    string Label,
    int? PersonId,
    string Identity,
    string Category,
    double Similarity,
    FaceState State,
    bool FireKnownEvent,
    bool FireUnknownEvent,
    bool FireReviewEvent = false,
    RecognitionEventReservation? Reservation = null,
    // REC-1 R4: frames behind a FUSED decision (0 = the single-frame decision
    // was used) and the fused embedding that was matched, for the harness.
    int FusedFrames = 0,
    float[]? FusedEmbedding = null);

public sealed record RecognitionEventReservation(Guid Id, string CameraKey, long Epoch, Guid TrackId,
    long EvidenceRevision, string Kind, int? PersonId, DateTime ObservedUtc, string CooldownKey);

public enum FrameDisposition
{
    Applied,
    StaleSequence,
    InactiveEpoch,
    Cancelled,
    QueueOverflow,
    /// <summary>Frame older than CameraSettings.MaxFrameAgeSeconds at processing time (late work is not fresh evidence).</summary>
    StaleCapture,
    /// <summary>Frame captured by a retired capture connection (reconnected after a stall/fault).</summary>
    RetiredCapture
}

public readonly record struct CameraFrameOrder(string CameraKey, long Generation, long Sequence);

public sealed record FrameOrderingStatistics(
    long Applied, long StaleResults, long InactiveEpochResults,
    long CancelledResults, long QueueDrops,
    long StaleCaptureResults = 0, long RetiredCaptureResults = 0);

public sealed record StabilizedFrame(
    long FrameNumber,
    StabilizedFace[] Faces,
    bool ShouldLog,
    string LogLabels,
    FrameDisposition Disposition = FrameDisposition.Applied);

/// <summary>
/// Per-camera recognition stabilization, restored from the
/// field-calibrated pre-migration worker (v7/v8.1):
///
///  - lightweight IoU face tracks with display-only identity HOLD through
///    quality rejection; valid Unknown evidence immediately ends the hold;
///  - confirmed-Unknown: an Unknown event fires only after a face stays
///    unrecognized for UnknownConfirmSeconds - one bad frame is not an
///    intruder;
///  - duplicate-identity demotion: the same person cannot appear on two
///    faces in one frame - the weaker claim demotes to Unknown;
///  - Known cooldown per camera+person; Unknown cooldown per live track,
///    so independently eligible Unknown faces do not suppress each other;
///  - state-change logging (log when WHO is visible changes, plus a
///    heartbeat every 300 frames);
///  - REC-1 R4, only with RecognitionSettings.TrackFusionEnabled: a track
///    keeps the embeddings of its recent frames while they all point at the
///    same gallery candidate, and from TrackFusionMinFrames frames on the
///    decision comes from their quality-weighted mean (same threshold,
///    margin and review rules). Dwell, cooldown and demotion are unchanged.
///
/// IoU alone cannot distinguish two Unknown people continuously sharing a box,
/// or prove identity through crossings/occlusion. Holds are display hints only;
/// fresh valid recognition is required for events after interrupted evidence.
/// Unknown admission history lives only on its track. Reacquisition after track
/// expiry, epoch replacement or inference failure requires new dwell but may
/// alert again for the same physical person; this tracker does not perform re-ID.
///
/// Thread-safe: consumers from the worker pool may call Apply for any
/// camera; sequence admission and state advancement share the same per-camera
/// lock. Inference stays parallel; a late result is discarded, never replayed
/// into newer tracking state. Explicit epochs prevent retired producers from
/// reviving state after a restart or reconfiguration.
/// </summary>
public class RecognitionStabilizer
{
    private readonly record struct FusionEntry(float[] Embedding, double Weight, DateTime Utc);

    /// <summary>Hard bound of a track's fusion buffer, whatever the window and frame rate.</summary>
    private const int MaxFusionBuffer = 32;

    private sealed class FaceTrack
    {
        // R4: recent embeddings of this track, all pointing at FusionCandidateId.
        // Allocated only when fusion is on.
        public List<FusionEntry>? Fusion;
        public int? FusionCandidateId;
        public readonly Guid Id = Guid.NewGuid();
        public long EvidenceRevision;
        public string EvidenceKey = "";
        public Guid? PendingId;
        public FaceRect Box = new(0, 0, 0, 0);
        public int? PersonId;
        public string? Identity;
        public string Category = PersonCategory.Normal;
        public double LastSimilarity;
        public DateTime LastReviewUtc;
        public DateTime? UnknownSinceUtc;
        // Bounded by live tracks, with no reusable camera/epoch/track-id keys.
        // Retain across evidence resets; discard only with the track itself.
        public DateTime? LastUnknownEventUtc;
        public DateTime LastConfirmedUtc;
        public DateTime LastSeenUtc;
        public bool UnknownEventSent;
        // R1: consecutive confirming frames for the CURRENT identity.
        // Resets on identity switch, missing/rejected evidence and duplicate demotion,
        // so a new identity must earn its own dwell (switch hysteresis).
        public int ConfirmStreak;
    }

    private sealed class CameraState
    {
        public readonly object Sync = new();
        public readonly List<FaceTrack> Tracks = new();
        public readonly Dictionary<Guid, RecognitionEventReservation> Pending = new();
        public readonly Dictionary<string, DateTime> LastEventUtc = new();
        public bool CoverageIncomplete;
        public long CoverageRevision;
        public long FrameCount;
        public string? LastLogState;
        public long Generation;
        public bool Active = true; // generation zero supports legacy direct callers
        public long LastSequence = long.MinValue;
        public bool NeedsFreshEvidence;
        public long Applied;
        public long StaleResults;
        public long InactiveEpochResults;
        public long CancelledResults;
        public long QueueDrops;
        public long StaleCaptureResults;
        public long RetiredCaptureResults;
    }

    private readonly RecognitionSettings _settings;
    private readonly Dictionary<string, CameraState> _cameras = new(StringComparer.Ordinal);
    private readonly object _camerasSync = new();

    public RecognitionStabilizer(IOptions<RecognitionSettings> options)
    {
        _settings = options.Value;
    }

    // Lifecycle and result admission use the SAME lock. A check performed
    // only before inference would race retirement while inference is running.
    public void BeginCameraEpoch(string cameraKey, long generation)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(generation);
        var state = GetCameraState(cameraKey);
        lock (state.Sync)
        {
            if (generation <= state.Generation)
                return;

            state.Generation = generation;
            state.Active = true;
            state.LastSequence = long.MinValue;
            state.NeedsFreshEvidence = false;
            state.Tracks.Clear();
            state.FrameCount = 0;
            state.LastLogState = null;
            // Keep Known-person cooldowns across live reconfiguration.
            // Unknown admission history belongs to the retired tracks; new
            // epoch tracks must earn fresh dwell, independently of old tracks.
        }
    }

    public void EndCameraEpoch(string cameraKey, long generation)
    {
        var state = GetCameraState(cameraKey);
        lock (state.Sync)
        {
            if (generation == state.Generation)
                state.Active = false;
        }
    }

    public void RecordDroppedFrame(CameraFrameOrder order, FrameDisposition reason)
    {
        var state = GetCameraState(order.CameraKey);
        lock (state.Sync)
            _ = Discard(state, reason);
    }

    public IReadOnlyDictionary<string, FrameOrderingStatistics> GetOrderingStatistics()
    {
        KeyValuePair<string, CameraState>[] snapshot;
        lock (_camerasSync)
            snapshot = _cameras.ToArray();

        var result = new Dictionary<string, FrameOrderingStatistics>(StringComparer.Ordinal);
        foreach (var (key, state) in snapshot)
        {
            lock (state.Sync)
                result[key] = new(state.Applied, state.StaleResults,
                    state.InactiveEpochResults, state.CancelledResults, state.QueueDrops,
                    state.StaleCaptureResults, state.RetiredCaptureResults);
        }
        return result;
    }

    private CameraState GetCameraState(string key)
    {
        lock (_camerasSync)
        {
            if (!_cameras.TryGetValue(key, out var state))
            {
                state = new CameraState();
                _cameras[key] = state;
            }
            return state;
        }
    }

    private static StabilizedFrame Discard(CameraState state, FrameDisposition reason)
    {
        switch (reason)
        {
            case FrameDisposition.StaleSequence: state.StaleResults++; break;
            case FrameDisposition.InactiveEpoch: state.InactiveEpochResults++; break;
            case FrameDisposition.Cancelled: state.CancelledResults++; break;
            case FrameDisposition.QueueOverflow: state.QueueDrops++; break;
            case FrameDisposition.StaleCapture: state.StaleCaptureResults++; break;
            case FrameDisposition.RetiredCapture: state.RetiredCaptureResults++; break;
            default: throw new ArgumentOutOfRangeException(nameof(reason));
        }
        return new(state.FrameCount, Array.Empty<StabilizedFace>(), false, "-", reason);
    }

    public StabilizedFrame Apply(
        string cameraName,
        DateTime nowUtc,
        CoreFaceDetection[] faces,
        FaceMatch?[] matches,
        bool[] quality,
        bool recognitionActive,
        CameraFrameOrder? order = null,
        CancellationToken cancellationToken = default,
        RecognitionFailure recognitionFailure = RecognitionFailure.None,
        bool validRecognition = true,
        bool coverageIncomplete = false,
        long coverageRevision = 0,
        TrackFusionInput? fusion = null)
    {
        // Production uses a producer sequence, not wall time. Timestamp order
        // remains available for existing direct callers without capture metadata.
        var stamp = order ?? new CameraFrameOrder(cameraName, 0, nowUtc.Ticks);
        var state = GetCameraState(stamp.CameraKey);

        lock (state.Sync)
        {
            if (cancellationToken.IsCancellationRequested)
                return Discard(state, FrameDisposition.Cancelled);
            if (!state.Active || state.Generation != stamp.Generation)
                return Discard(state, FrameDisposition.InactiveEpoch);
            if (stamp.Sequence <= state.LastSequence)
                return Discard(state, FrameDisposition.StaleSequence);

            state.LastSequence = stamp.Sequence;
            state.Applied++;
            state.FrameCount++;

            if (recognitionFailure != RecognitionFailure.None)
            {
                // Admission still consumes the P1 sequence. Failed evidence must
                // not survive into confirmation, unknown dwell or identity hold.
                // Invalidate this camera's frame as a whole when any face fails;
                // partial inference cannot safely establish track continuity.
                state.Tracks.Clear();
                state.NeedsFreshEvidence = true;
                bool changed = state.LastLogState != "RecognitionUnavailable";
                state.LastLogState = "RecognitionUnavailable";
                return new(state.FrameCount, faces.Select(face => new StabilizedFace(
                    face, "Recognition unavailable", null, "RecognitionUnavailable",
                    PersonCategory.Normal, 0, FaceState.RecognitionUnavailable, false, false)).ToArray(),
                    changed, "Recognition unavailable");
            }

            bool recovering = state.NeedsFreshEvidence;
            if (recovering)
            {
                // Rejected crops/empty frames after an outage cannot start the
                // recovery dwell. The first successful recognition starts it.
                state.Tracks.Clear();
                if (validRecognition) state.NeedsFreshEvidence = false;
            }

            // Coverage changes reset authority, NOT geometric tracks. Revision
            // also catches a gap repaired between two camera frames.
            coverageIncomplete |= matches.Any(m => m?.CoverageIncomplete == true);
            if (state.CoverageIncomplete != coverageIncomplete || state.CoverageRevision != coverageRevision)
            {
                foreach (var track in state.Tracks) { ResetIdentityEvidence(track); SetEvidence(track, ""); }
                state.CoverageIncomplete = coverageIncomplete;
                state.CoverageRevision = coverageRevision;
            }

            // Expire BEFORE association: refreshing LastSeenUtc first revives
            // an overlapping replacement with the old person's history.
            state.Tracks.RemoveAll(t => (nowUtc - t.LastSeenUtc).TotalSeconds > 1.0);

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
                    best = new FaceTrack();
                    state.Tracks.Add(best);
                }

                taken.Add(best);
                best.Box = faces[i].Box;
                best.LastSeenUtc = nowUtc;
                assigned[i] = best;
            }

            // An unobserved track may keep a brief display hold, but missing
            // detections cannot bridge a consecutive confirmation/dwell period.
            foreach (var track in state.Tracks.Where(t => !taken.Contains(t)))
            {
                track.ConfirmStreak = 0;
                track.UnknownSinceUtc = null;
                ClearFusion(track); // a gap in detection is not bridged by old embeddings either
                SetEvidence(track, "");
            }

            // --- REC-1 R4: fused decision per track (only with the flag on) ---
            // effective[i] is what Decide sees: the fused match when the track
            // has enough agreeing frames, else the frame's own match.
            var effective = matches;
            int[]? fusedFrames = null;
            float[]?[]? fusedEmbeddings = null;
            if (_settings.TrackFusionEnabled && recognitionActive && fusion != null &&
                fusion.Samples.Length == faces.Length)
            {
                effective = (FaceMatch?[])matches.Clone();
                fusedFrames = new int[faces.Length];
                fusedEmbeddings = new float[]?[faces.Length];
                for (int i = 0; i < faces.Length; i++)
                {
                    var fused = FuseTrack(assigned[i], matches[i], quality[i], fusion.Samples[i], fusion.Match,
                        nowUtc, coverageIncomplete, coverageRevision, out int frames, out var fusedEmbedding);
                    if (fused == null) continue;
                    effective[i] = fused;
                    fusedFrames[i] = frames;
                    fusedEmbeddings[i] = fusedEmbedding;
                }
            }
            else
            {
                // Flag off (or switched off while running): no track keeps a buffer.
                foreach (var track in assigned) if (track.Fusion is { Count: > 0 }) ClearFusion(track);
            }

            // --- Decide per face ---
            var results = new StabilizedFace[faces.Length];

            for (int i = 0; i < faces.Length; i++)
            {
                results[i] = Decide(
                    faces[i], assigned[i], effective[i], quality[i],
                    recognitionActive, nowUtc, state, cameraName, coverageIncomplete);
                if (fusedFrames != null && fusedFrames[i] > 0)
                    results[i] = results[i] with { FusedFrames = fusedFrames[i], FusedEmbedding = fusedEmbeddings![i] };
            }

            DemoteDuplicateIdentities(results, assigned);
            for (int i = 0; i < results.Length; i++)
            {
                var result = results[i]; var track = assigned[i];
                string evidence = result.State == FaceState.Confirmed ? $"Known:{result.PersonId}"
                    : result.State == FaceState.CoverageReview ? "Review"
                    : result.State == FaceState.Unknown && effective[i]?.IsMatch == false ? "Unknown" : "";
                SetEvidence(track, evidence);
                bool eligible = result.FireKnownEvent || result.FireUnknownEvent || result.FireReviewEvent;
                RecognitionEventReservation? reservation = null;
                if (eligible && track.PendingId == null && state.Pending.Count < 64 &&
                    (!result.FireKnownEvent || !state.Pending.Values.Any(r => r.Epoch == stamp.Generation && r.PersonId == result.PersonId)))
                {
                    reservation = new(Guid.NewGuid(), stamp.CameraKey, stamp.Generation, track.Id,
                        track.EvidenceRevision, result.FireKnownEvent ? "Known" : result.FireReviewEvent ? "Review" : "Unknown",
                        result.PersonId, nowUtc, cameraName + "|person:" + result.PersonId);
                    state.Pending.Add(reservation.Id, reservation); track.PendingId = reservation.Id;
                }
                results[i] = result with { FireKnownEvent = result.FireKnownEvent && reservation != null,
                    FireUnknownEvent = result.FireUnknownEvent && reservation != null,
                    FireReviewEvent = result.FireReviewEvent && reservation != null, Reservation = reservation };
            }

            // --- State-change logging key (identities, not scores) ---
            var identities = results
                .Select(r => r.PersonId.HasValue ? $"PersonId:{r.PersonId.Value}" : r.Identity)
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

    // REC-1 R4. Returns the fused match to decide with, or null to keep the
    // frame's own match. The buffer only ever holds frames whose best gallery
    // candidate is the same person; anything else starts it again.
    private FaceMatch? FuseTrack(
        FaceTrack track, FaceMatch? match, bool quality, TrackFusionSample? sample,
        Func<float[], FaceMatch?> matcher, DateTime nowUtc, bool coverageIncomplete, long coverageRevision,
        out int frames, out float[]? fusedEmbedding)
    {
        frames = 0;
        fusedEmbedding = null;

        if (coverageIncomplete || match?.CoverageIncomplete == true)
        {
            ClearFusion(track);
            return null;
        }

        // A gated or blurred frame adds nothing and contradicts nothing: the
        // buffer waits (the window still ages it out).
        if (!quality || match == null || sample == null)
            return null;

        int? candidate = match.IsMatch ? match.PersonId : match.BestCandidateId;
        if (candidate == null)
        {
            ClearFusion(track);
            return null;
        }

        var buffer = track.Fusion ??= new List<FusionEntry>();
        // This frame points at someone else: it disagrees with the track.
        // Start again from this frame alone.
        if (buffer.Count > 0 && track.FusionCandidateId != candidate)
            buffer.Clear();
        track.FusionCandidateId = candidate;

        double window = Math.Max(0, _settings.TrackFusionWindowSeconds);
        buffer.RemoveAll(entry => (nowUtc - entry.Utc).TotalSeconds > window);
        if (buffer.Count >= MaxFusionBuffer)
            buffer.RemoveAt(0);
        buffer.Add(new FusionEntry(sample.Embedding, sample.Weight, nowUtc));

        if (buffer.Count < Math.Max(2, _settings.TrackFusionMinFrames))
            return null; // too few frames: the single-frame decision stands

        var chosen = buffer
            .OrderByDescending(entry => entry.Weight).ThenByDescending(entry => entry.Utc)
            .Take(Math.Max(2, _settings.TrackFusionMaxFrames))
            .Select(entry => new TrackFusionSample(entry.Embedding, entry.Weight))
            .ToList();
        float[]? fused = TrackFusion.Fuse(chosen);
        if (fused == null)
            return null;

        FaceMatch? fusedMatch = matcher(fused);
        // No answer, or one from another gallery state than this frame's:
        // keep the frame's own (already validated) match.
        if (fusedMatch == null || fusedMatch.CoverageIncomplete || fusedMatch.CoverageRevision != coverageRevision)
            return null;

        // The mean accepted someone no single frame pointed at: trust neither
        // the buffer nor that answer.
        if (fusedMatch.IsMatch && fusedMatch.PersonId != candidate)
        {
            ClearFusion(track);
            return null;
        }

        frames = chosen.Count;
        fusedEmbedding = fused;
        return fusedMatch;
    }

    private static void ClearFusion(FaceTrack track)
    {
        track.Fusion?.Clear();
        track.FusionCandidateId = null;
    }

    private static void SetEvidence(FaceTrack track, string key)
    {
        if (track.EvidenceKey == key && key.Length > 0) return;
        track.EvidenceKey = key; track.EvidenceRevision++; track.PendingId = null;
    }

    public bool IsReservationCurrent(RecognitionEventReservation reservation)
    {
        var state = GetCameraState(reservation.CameraKey);
        lock (state.Sync) return state.Active && state.Generation == reservation.Epoch &&
            state.Pending.TryGetValue(reservation.Id, out var pending) && pending == reservation &&
            state.Tracks.Any(t => t.Id == reservation.TrackId && t.EvidenceRevision == reservation.EvidenceRevision && t.PendingId == reservation.Id);
    }

    // Release abandons unsubmitted preparation, or retires a reconciled stale
    // reservation. An uncertain DB result keeps its key until reconciliation.
    public void ReleaseEvent(RecognitionEventReservation reservation, bool invalidateEvidence = false)
    {
        var state = GetCameraState(reservation.CameraKey);
        lock (state.Sync)
        {
            if (!state.Pending.Remove(reservation.Id)) return;
            var track = state.Tracks.FirstOrDefault(t => t.Id == reservation.TrackId);
            if (track?.PendingId == reservation.Id)
            {
                track.PendingId = null;
                if (invalidateEvidence && state.Generation == reservation.Epoch && track.EvidenceRevision == reservation.EvidenceRevision)
                { ResetIdentityEvidence(track); SetEvidence(track, ""); }
            }
        }
    }

    public bool AcknowledgeEvent(RecognitionEventReservation reservation)
    {
        var state = GetCameraState(reservation.CameraKey);
        lock (state.Sync)
        {
            bool current = IsReservationCurrent(reservation);
            ReleaseEvent(reservation);
            if (!current) return false;
            var track = state.Tracks.Single(t => t.Id == reservation.TrackId);
            if (reservation.Kind == "Known") state.LastEventUtc[reservation.CooldownKey] = reservation.ObservedUtc;
            else if (reservation.Kind == "Review") track.LastReviewUtc = reservation.ObservedUtc;
            else { track.LastUnknownEventUtc = reservation.ObservedUtc; track.UnknownEventSent = true; }
            return true;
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
        string cameraName, bool coverageIncomplete)
    {
        if (!recognitionActive)
        {
            return new StabilizedFace(
                face, $"Face {face.Score:F2}", null, "Face",
                PersonCategory.Normal, face.Score,
                FaceState.DetectionOnly, false, false);
        }

        if (coverageIncomplete || match?.CoverageIncomplete == true)
        {
            ResetIdentityEvidence(track);
            bool review = quality && match != null;
            bool fire = review && (nowUtc - track.LastReviewUtc).TotalSeconds >= _settings.EventCooldownSeconds;
            // The reservation acknowledgement advances this cooldown after commit.
            return new(face, review ? IdentityReview.Label + " - coverage incomplete" : "Low quality",
                null, review ? IdentityReview.Label : "LowQuality", IdentityReview.CoverageIncomplete,
                match?.Similarity ?? 0, review ? FaceState.CoverageReview : FaceState.LowQuality,
                false, false, fire);
        }

        if (!quality || match == null)
        {
            // No identity evidence: retain only a bounded display hold. Break
            // confirmation and Unknown dwell; never manufacture an Unknown.
            track.ConfirmStreak = 0;
            track.UnknownSinceUtc = null;
            if (track.Identity != null &&
                (nowUtc - track.LastConfirmedUtc).TotalSeconds <= _settings.IdentityHoldSeconds)
            {
                var (heldLabel, _) = Describe(track.Identity, track.LastSimilarity, track.Category);
                return new(face, heldLabel, track.PersonId, track.Identity, track.Category,
                    track.LastSimilarity, FaceState.Held, false, false);
            }
            track.PersonId = null;
            track.Identity = null;
            return new(face, "Low quality", null, "LowQuality", PersonCategory.Normal,
                0, FaceState.LowQuality, false, false);
        }

        if (match is { IsMatch: true } && match.PersonId is int matchedPersonId)
        {
            // R1 dwell: a single frame no longer fires a known event. The
            // streak resets when the track's identity changes, so an
            // identity flip must re-earn its frames.
            track.ConfirmStreak = track.PersonId == matchedPersonId
                ? track.ConfirmStreak + 1
                : 1;

            track.PersonId = matchedPersonId;
            track.Identity = match.PersonName;
            track.Category = match.Category;
            track.LastSimilarity = match.Similarity;
            track.LastConfirmedUtc = nowUtc;
            track.UnknownSinceUtc = null;
            track.UnknownEventSent = false; // a later Unknown period earns its own dwell

            bool fire =
                track.ConfirmStreak >= Math.Max(1, _settings.KnownConfirmFrames) &&
                PassCooldown(
                    state, cameraName, $"person:{matchedPersonId}", nowUtc);

            var (label, _) = Describe(match.PersonName, match.Similarity, match.Category);

            return new StabilizedFace(
                face, label, matchedPersonId, match.PersonName, match.Category,
                match.Similarity, FaceState.Confirmed, fire, false);
        }

        // Successful matching accepted no identity. IoU is geometry, not proof
        // that the old Known person still occupies this box. End authority now.
        track.PersonId = null;
        track.Identity = null;
        track.Category = PersonCategory.Normal;
        track.ConfirmStreak = 0;
        track.LastConfirmedUtc = default;
        track.LastSimilarity = 0;
        track.UnknownSinceUtc ??= nowUtc;
        double similarity = match.Similarity;

        bool fireUnknown = false;

        // Only valid Unknown evidence earns dwell. One continuous Unknown
        // period emits once; a re-armed period on this same track must also
        // respect its own cooldown. Other tracks never consume that budget.
        // Decide and these mutations run under the admitted camera's Sync lock.
        if (!track.UnknownEventSent &&
            (nowUtc - track.UnknownSinceUtc.Value).TotalSeconds >= _settings.UnknownConfirmSeconds &&
            (!track.LastUnknownEventUtc.HasValue ||
                (nowUtc - track.LastUnknownEventUtc.Value).TotalSeconds >= _settings.EventCooldownSeconds))
        {
            fireUnknown = true; // acknowledgement, not candidacy, consumes it
        }

        string unknownLabel = $"Unknown {similarity:F2}";

        return new StabilizedFace(
            face, unknownLabel, null, "Unknown", PersonCategory.Normal,
            similarity, FaceState.Unknown, false, fireUnknown);
    }

    private static void ResetIdentityEvidence(FaceTrack track)
    {
        track.PersonId = null;
        track.Identity = null;
        track.Category = PersonCategory.Normal;
        track.ConfirmStreak = 0;
        track.UnknownSinceUtc = null;
        track.UnknownEventSent = false;
        track.LastConfirmedUtc = default;
        track.LastSimilarity = 0;
        ClearFusion(track);
        // Retain review/Unknown cooldowns and box/last-seen observation history.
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

        return true;
    }

    private static void DemoteDuplicateIdentities(
        StabilizedFace[] results, FaceTrack[] assigned)
    {
        for (int i = 0; i < results.Length; i++)
        {
            int? personId = results[i].PersonId;
            if (!personId.HasValue)
                continue;

            for (int j = i + 1; j < results.Length; j++)
            {
                if (results[j].PersonId != personId)
                    continue;

                // PersonId, not display name, is the identity invariant.
                // Two different people may legitimately share a name.
                int weaker =
                    assigned[i].LastSimilarity >= assigned[j].LastSimilarity ? j : i;

                results[weaker] = results[weaker] with
                {
                    Label = $"Unknown {assigned[weaker].LastSimilarity:F2}",
                    PersonId = null,
                    Identity = "Unknown",
                    Category = PersonCategory.Normal,
                    State = FaceState.Unknown,
                    FireKnownEvent = false
                };

                assigned[weaker].PersonId = null;
                assigned[weaker].Identity = null;
                assigned[weaker].ConfirmStreak = 0;
                ClearFusion(assigned[weaker]);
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
