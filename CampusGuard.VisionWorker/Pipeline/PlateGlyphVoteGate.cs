using System.Collections.Concurrent;
using CampusGuard.Infrastructure.AI.Anpr;

namespace CampusGuard.VisionWorker.Pipeline;

/// <summary>
/// U19.4: aggregates O/Q glyph evidence across several consensus-level plate
/// observations. A single crop, reflection or compression artifact is never
/// allowed to rewrite O to Q. The decision is locked for the active camera
/// session and reset only after sustained explicit plate absence or when a
/// genuinely different plate appears.
/// </summary>
public sealed class PlateGlyphVoteGate
{
    private readonly ConcurrentDictionary<string, CameraState> _states =
        new(StringComparer.OrdinalIgnoreCase);

    public PlateGlyphVoteDecision Observe(
        string cameraName,
        string rawPlate,
        PlateGlyphInspection inspection,
        DateTime nowUtc,
        int minimumSamples,
        int minimumQVotes,
        double minimumQVoteRatio,
        double minimumAverageQStrength)
    {
        string raw = PlateCanonicalTrackGate.Normalize(rawPlate);
        if (raw.Length == 0)
            return PlateGlyphVoteDecision.Rejected("empty-normalized-plate");

        int prefixLength = raw.TakeWhile(char.IsLetter).Count();
        int[] ambiguousIndices = Enumerable.Range(0, prefixLength)
            .Where(index => raw[index] is 'O' or 'Q')
            .ToArray();

        if (ambiguousIndices.Length == 0)
            return PlateGlyphVoteDecision.Final(
                raw,
                raw,
                Array.Empty<int>(),
                Array.Empty<PlateGlyphPositionVote>(),
                "no-o-q-in-alphabetic-prefix",
                sampleCount: 0,
                isNewDecision: false);

        minimumSamples = Math.Max(2, minimumSamples);
        minimumQVotes = Math.Clamp(minimumQVotes, 1, minimumSamples);
        minimumQVoteRatio = Math.Clamp(minimumQVoteRatio, 0.5, 1.0);
        minimumAverageQStrength = Math.Clamp(minimumAverageQStrength, 0.0, 1.0);

        CameraState state = _states.GetOrAdd(cameraName, static _ => new CameraState());
        lock (state.Sync)
        {
            if (state.Active == null ||
                !PlateCanonicalTrackGate.AreEquivalent(state.Active.Representative, raw))
            {
                state.Active = new GlyphSession(raw, ambiguousIndices, nowUtc);
            }

            GlyphSession session = state.Active!;
            session.LastPresenceUtc = nowUtc;
            session.MissingSinceUtc = null;

            if (session.Decision != null)
                return session.ApplyLockedDecision(raw, isNewDecision: false);

            session.Add(raw, inspection);

            if (session.SampleCount < minimumSamples)
            {
                return PlateGlyphVoteDecision.Pending(
                    raw,
                    "waiting-for-multi-frame-glyph-samples",
                    session.SampleCount,
                    session.SnapshotVotes());
            }

            char[] resolved = raw.ToCharArray();
            var trusted = new List<int>();
            var summaries = new List<PlateGlyphPositionVote>();

            foreach (int index in session.AmbiguousIndices)
            {
                GlyphPositionAccumulator accumulator = session.Positions[index];
                PlateGlyphPositionVote summary = accumulator.Summarize(index, session.SampleCount);
                summaries.Add(summary);

                bool chooseQ =
                    summary.QVotes >= minimumQVotes &&
                    summary.QVoteRatio >= minimumQVoteRatio &&
                    summary.AverageQStrength >= minimumAverageQStrength;

                if (index >= resolved.Length)
                    continue;

                resolved[index] = chooseQ ? 'Q' : 'O';
                if (chooseQ)
                    trusted.Add(index);
            }

            string finalPlate = new(resolved);
            session.Decision = new LockedDecision(finalPlate, trusted.ToArray(), summaries.ToArray());

            string reason = trusted.Count > 0
                ? "multi-frame-q-tail-confirmed"
                : "multi-frame-evidence-preserved-o";

            return PlateGlyphVoteDecision.Final(
                raw,
                finalPlate,
                trusted,
                summaries,
                reason,
                session.SampleCount,
                isNewDecision: true);
        }
    }

    public void ObservePresence(string cameraName, DateTime nowUtc)
    {
        if (!_states.TryGetValue(cameraName, out CameraState? state))
            return;

        lock (state.Sync)
        {
            if (state.Active == null)
                return;

            state.Active.LastPresenceUtc = nowUtc;
            state.Active.MissingSinceUtc = null;
        }
    }

    public bool ObserveNoPlate(string cameraName, DateTime nowUtc, double leaveSeconds)
    {
        leaveSeconds = Math.Max(1.0, leaveSeconds);
        if (!_states.TryGetValue(cameraName, out CameraState? state))
            return false;

        lock (state.Sync)
        {
            if (state.Active == null)
                return false;

            state.Active.MissingSinceUtc ??= nowUtc;
            if ((nowUtc - state.Active.MissingSinceUtc.Value).TotalSeconds < leaveSeconds)
                return false;

            state.Active = null;
            return true;
        }
    }

    public void Reset(string cameraName) => _states.TryRemove(cameraName, out _);

    private sealed class CameraState
    {
        public object Sync { get; } = new();
        public GlyphSession? Active { get; set; }
    }

    private sealed class GlyphSession
    {
        public GlyphSession(string representative, IEnumerable<int> indices, DateTime nowUtc)
        {
            Representative = representative;
            AmbiguousIndices = indices.Distinct().OrderBy(index => index).ToArray();
            Positions = AmbiguousIndices.ToDictionary(
                index => index,
                _ => new GlyphPositionAccumulator());
            LastPresenceUtc = nowUtc;
        }

        public string Representative { get; }
        public int[] AmbiguousIndices { get; }
        public Dictionary<int, GlyphPositionAccumulator> Positions { get; }
        public int SampleCount { get; private set; }
        public DateTime LastPresenceUtc { get; set; }
        public DateTime? MissingSinceUtc { get; set; }
        public LockedDecision? Decision { get; set; }

        public void Add(string raw, PlateGlyphInspection inspection)
        {
            SampleCount++;
            var evidenceByIndex = inspection.Observations
                .GroupBy(observation => observation.CharacterIndex)
                .ToDictionary(group => group.Key, group => group.First());

            foreach (int index in AmbiguousIndices)
            {
                if (index >= raw.Length)
                {
                    Positions[index].AddUnavailable();
                    continue;
                }

                char value = raw[index];
                if (value == 'Q')
                {
                    // A direct CRNN Q is strong evidence, but it still joins
                    // the same multi-frame vote instead of locking instantly.
                    Positions[index].AddQ(1.0, directOcrQ: true);
                    continue;
                }

                if (value != 'O' ||
                    !evidenceByIndex.TryGetValue(index, out PlateGlyphObservation? evidence) ||
                    !evidence.EvidenceAvailable)
                {
                    Positions[index].AddUnavailable();
                    continue;
                }

                if (evidence.Analysis.LooksLikeQ)
                    Positions[index].AddQ(evidence.Analysis.Score, directOcrQ: false);
                else
                    Positions[index].AddO();
            }
        }

        public IReadOnlyList<PlateGlyphPositionVote> SnapshotVotes() =>
            AmbiguousIndices
                .Select(index => Positions[index].Summarize(index, SampleCount))
                .ToArray();

        public PlateGlyphVoteDecision ApplyLockedDecision(string raw, bool isNewDecision)
        {
            LockedDecision decision = Decision!;
            char[] resolved = raw.ToCharArray();
            foreach (int index in AmbiguousIndices)
            {
                if (index >= resolved.Length || index >= decision.Plate.Length)
                    continue;

                resolved[index] = decision.Plate[index];
            }

            return PlateGlyphVoteDecision.Final(
                raw,
                new string(resolved),
                decision.TrustedIndices,
                decision.Votes,
                "locked-multi-frame-glyph-decision",
                SampleCount,
                isNewDecision);
        }
    }

    private sealed class GlyphPositionAccumulator
    {
        public int QVotes { get; private set; }
        public int OVotes { get; private set; }
        public int UnavailableVotes { get; private set; }
        public int DirectOcrQVotes { get; private set; }
        public double QStrengthTotal { get; private set; }

        public void AddQ(double strength, bool directOcrQ)
        {
            QVotes++;
            QStrengthTotal += Math.Clamp(strength, 0, 1);
            if (directOcrQ)
                DirectOcrQVotes++;
        }

        public void AddO() => OVotes++;
        public void AddUnavailable() => UnavailableVotes++;

        public PlateGlyphPositionVote Summarize(int index, int sampleCount)
        {
            double ratio = sampleCount == 0 ? 0 : QVotes / (double)sampleCount;
            double averageStrength = QVotes == 0 ? 0 : QStrengthTotal / QVotes;
            return new PlateGlyphPositionVote(
                index,
                sampleCount,
                QVotes,
                OVotes,
                UnavailableVotes,
                DirectOcrQVotes,
                ratio,
                averageStrength);
        }
    }

    private sealed record LockedDecision(
        string Plate,
        int[] TrustedIndices,
        PlateGlyphPositionVote[] Votes);
}

public sealed record PlateGlyphVoteDecision(
    PlateGlyphVoteStatus Status,
    string? RawPlate,
    string? ResolvedPlate,
    IReadOnlyList<int> TrustedCharacterIndices,
    IReadOnlyList<PlateGlyphPositionVote> PositionVotes,
    string Reason,
    int SampleCount,
    bool IsNewDecision)
{
    public static PlateGlyphVoteDecision Pending(
        string raw,
        string reason,
        int sampleCount,
        IReadOnlyList<PlateGlyphPositionVote> votes) =>
        new(
            PlateGlyphVoteStatus.Pending,
            raw,
            null,
            Array.Empty<int>(),
            votes,
            reason,
            sampleCount,
            false);

    public static PlateGlyphVoteDecision Final(
        string raw,
        string resolved,
        IReadOnlyList<int> trustedIndices,
        IReadOnlyList<PlateGlyphPositionVote> votes,
        string reason,
        int sampleCount,
        bool isNewDecision) =>
        new(
            PlateGlyphVoteStatus.Final,
            raw,
            resolved,
            trustedIndices,
            votes,
            reason,
            sampleCount,
            isNewDecision);

    public static PlateGlyphVoteDecision Rejected(string reason) =>
        new(
            PlateGlyphVoteStatus.Rejected,
            null,
            null,
            Array.Empty<int>(),
            Array.Empty<PlateGlyphPositionVote>(),
            reason,
            0,
            false);
}

public enum PlateGlyphVoteStatus
{
    Pending,
    Final,
    Rejected
}

public sealed record PlateGlyphPositionVote(
    int CharacterIndex,
    int SampleCount,
    int QVotes,
    int OVotes,
    int UnavailableVotes,
    int DirectOcrQVotes,
    double QVoteRatio,
    double AverageQStrength);
