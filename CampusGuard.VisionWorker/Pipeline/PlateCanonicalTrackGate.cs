using System.Collections.Concurrent;

namespace CampusGuard.VisionWorker.Pipeline;

/// <summary>
/// U19.3: keeps one canonical plate identity per active vehicle/camera
/// session. Temporal consensus removes frame noise, but a stationary car can
/// still produce different accepted strings after each cooldown (for example
/// BQE469, BQE4GS and BOE469). This gate performs position-aware voting for
/// the common Pakistani LLL-NNN shape, locks the strongest canonical plate,
/// and suppresses all confusion-equivalent rereads until the plate has been
/// absent for the configured leave interval.
/// </summary>
public sealed class PlateCanonicalTrackGate
{
    private readonly ConcurrentDictionary<string, CameraState> _states =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Call for a frame where a credible plate detection is still visible but
    /// temporal consensus has not emitted a candidate yet. This keeps the
    /// active vehicle session alive without creating a new track.
    /// </summary>
    // Called only after the spatial scope has retired, under camera admission.
    public void Reset(string scope) => _states.TryRemove(scope, out _);

    public PlateTrackPresenceDecision ObservePresence(
        string cameraName,
        DateTime nowUtc,
        double leaveSeconds)
    {
        leaveSeconds = Math.Max(1.0, leaveSeconds);
        if (!_states.TryGetValue(cameraName, out CameraState? state))
            return PlateTrackPresenceDecision.NoChange;

        lock (state.Sync)
        {
            if (state.Active == null)
                return PlateTrackPresenceDecision.NoChange;

            // A stream outage is not proof that the vehicle left. Only
            // explicit processed frames with no plate start the leave timer.
            state.Active.MissingSinceUtc = null;
            state.Active.LastPresenceUtc = nowUtc;
            return PlateTrackPresenceDecision.NoChange;
        }
    }

    /// <summary>
    /// Call for an ANPR frame with no usable plate detection. The active track
    /// closes only after a sustained absence, so short OCR/detector misses do
    /// not create false leave/re-entry cycles.
    /// </summary>
    public PlateTrackPresenceDecision ObserveNoPlate(
        string cameraName,
        DateTime nowUtc,
        double leaveSeconds)
    {
        leaveSeconds = Math.Max(1.0, leaveSeconds);
        if (!_states.TryGetValue(cameraName, out CameraState? state))
            return PlateTrackPresenceDecision.NoChange;

        lock (state.Sync)
        {
            if (state.Active == null)
                return PlateTrackPresenceDecision.NoChange;

            state.Active.MissingSinceUtc ??= nowUtc;
            if ((nowUtc - state.Active.MissingSinceUtc.Value).TotalSeconds < leaveSeconds)
                return PlateTrackPresenceDecision.NoChange;

            string? ended = state.Active.LockedCanonical;
            state.Active = null;
            return PlateTrackPresenceDecision.Ended(ended, "plate-absent-long-enough");
        }
    }

    /// <summary>
    /// Adds one consensus-level candidate. trustedCharacterIndices contains
    /// positions changed by visual glyph analysis (for example O->Q). An
    /// authoritative identity match trusts the whole resolved string.
    /// </summary>
    public PlateCanonicalTrackDecision ObserveCandidate(
        string cameraName,
        string candidateText,
        DateTime nowUtc,
        IReadOnlyCollection<int>? trustedCharacterIndices = null,
        bool authoritativeResolution = false,
        bool deferCommit = false)
    {
        string raw = Normalize(candidateText);
        if (raw.Length == 0)
            return PlateCanonicalTrackDecision.Rejected("empty-normalized-candidate");

        var state = _states.GetOrAdd(cameraName, static _ => new CameraState());
        var observation = PlateObservation.Create(
            raw,
            trustedCharacterIndices,
            authoritativeResolution);

        lock (state.Sync)
        {
            if (state.Active == null || !state.Active.IsCompatible(observation))
            {
                state.Active = new ActiveTrack(observation, nowUtc);
                return state.Active.DecideAfterObservation(raw, isNewTrack: true, deferCommit);
            }

            state.Active.Add(observation, nowUtc);

            if (state.Active.EventEmitted || state.Active.PendingId != Guid.Empty)
            {
                return PlateCanonicalTrackDecision.Suppressed(
                    state.Active.LockedCanonical ?? raw,
                    raw,
                    "same-active-vehicle-track",
                    state.Active.ObservationCount);
            }

            return state.Active.DecideAfterObservation(raw, isNewTrack: false, deferCommit);
        }
    }

    // Exact reservation identity fences identity replacement and scope retirement.
    public bool Acknowledge(string scope, Guid reservationId)
    {
        if (reservationId == Guid.Empty || !_states.TryGetValue(scope, out var state)) return false;
        lock (state.Sync)
        {
            if (state.Active?.PendingId != reservationId) return false;
            state.Active.PendingId = Guid.Empty;
            state.Active.EventEmitted = true;
            return true;
        }
    }
    public void Release(string scope, Guid reservationId)
    {
        if (reservationId == Guid.Empty || !_states.TryGetValue(scope, out var state)) return;
        lock (state.Sync)
            if (state.Active?.PendingId == reservationId) state.Active.PendingId = Guid.Empty;
    }

    public static string Normalize(string? value) =>
        new((value ?? string.Empty)
            .Where(char.IsLetterOrDigit)
            .Select(char.ToUpperInvariant)
            .ToArray());

    /// <summary>
    /// Confusion-aware equivalence used to keep noisy reads on one vehicle
    /// track. Six-character reads are compared as LLL-NNN; other formats use
    /// a conservative edit-distance fallback.
    /// </summary>
    public static bool AreEquivalent(string? left, string? right)
    {
        string a = Normalize(left);
        string b = Normalize(right);
        if (a.Length == 0 || b.Length == 0)
            return false;

        if (a.Length == 6 && b.Length == 6 &&
            LooksLikeThreeLetterThreeDigitPlate(a) &&
            LooksLikeThreeLetterThreeDigitPlate(b))
        {
            for (int index = 0; index < 6; index++)
            {
                HashSet<char> aOptions = CanonicalOptions(a[index], index);
                HashSet<char> bOptions = CanonicalOptions(b[index], index);
                if (!aOptions.Overlaps(bOptions))
                    return false;
            }

            return true;
        }

        return PlateConsensusGate.EditDistance(a, b) <= 1;
    }

    private static bool LooksLikeThreeLetterThreeDigitPlate(string text)
    {
        if (text.Length != 6)
            return false;

        int prefixSignals = text[..3].Count(c => char.IsLetter(c) || PrefixDigitToLetter(c) != null);
        int suffixSignals = text[3..].Count(c => char.IsDigit(c) || NumericAlternatives(c).Count > 0);
        return prefixSignals >= 2 && suffixSignals >= 2;
    }

    private static HashSet<char> CanonicalOptions(char raw, int index)
    {
        raw = char.ToUpperInvariant(raw);

        if (index < 3)
        {
            var result = new HashSet<char>();
            if (char.IsLetter(raw))
            {
                result.Add(raw);
                if (raw == 'O') result.Add('Q');
                if (raw == 'Q') result.Add('O');
                return result;
            }

            char? mapped = PrefixDigitToLetter(raw);
            if (mapped != null)
                result.Add(mapped.Value);
            return result;
        }

        if (char.IsDigit(raw))
            return new HashSet<char> { raw };

        return NumericAlternatives(raw);
    }

    private static char? PrefixDigitToLetter(char value) => value switch
    {
        '0' => 'O',
        '1' => 'I',
        '2' => 'Z',
        '4' => 'A',
        '5' => 'S',
        '6' => 'G',
        '8' => 'B',
        _ => null
    };

    private static HashSet<char> NumericAlternatives(char value) =>
        char.ToUpperInvariant(value) switch
        {
            'O' or 'Q' or 'D' => new HashSet<char> { '0' },
            'I' or 'L' => new HashSet<char> { '1' },
            'Z' => new HashSet<char> { '2' },
            'A' => new HashSet<char> { '4' },
            // S is genuinely ambiguous in plate fonts. Do not force 5 or 9;
            // retain both until a numeric anchor arrives in another read.
            'S' => new HashSet<char> { '5', '9' },
            'G' => new HashSet<char> { '6' },
            'T' => new HashSet<char> { '7' },
            'B' => new HashSet<char> { '8' },
            _ => new HashSet<char>()
        };

    private sealed class CameraState
    {
        public object Sync { get; } = new();
        public ActiveTrack? Active { get; set; }
    }

    private sealed class ActiveTrack
    {
        private readonly PositionVote[]? _votes;
        private readonly string _representative;

        public ActiveTrack(PlateObservation first, DateTime nowUtc)
        {
            _representative = first.RawText;
            FirstSeenUtc = nowUtc;
            LastPresenceUtc = nowUtc;
            MissingSinceUtc = null;
            ObservationCount = 0;

            if (first.IsThreeLetterThreeDigit)
                _votes = Enumerable.Range(0, 6).Select(_ => new PositionVote()).ToArray();

            Add(first, nowUtc);
        }

        public DateTime FirstSeenUtc { get; }
        public DateTime LastPresenceUtc { get; set; }
        public DateTime? MissingSinceUtc { get; set; }
        public int ObservationCount { get; private set; }
        public bool EventEmitted { get; set; }
        public Guid PendingId { get; set; }
        public string? LockedCanonical { get; private set; }

        public bool IsCompatible(PlateObservation observation)
        {
            string comparison = LockedCanonical ?? _representative;
            return AreEquivalent(comparison, observation.RawText);
        }

        public void Add(PlateObservation observation, DateTime nowUtc)
        {
            LastPresenceUtc = nowUtc;
            MissingSinceUtc = null;
            ObservationCount++;

            if (_votes == null || !observation.IsThreeLetterThreeDigit)
                return;

            for (int index = 0; index < 6; index++)
                AddPositionVotes(_votes[index], observation, index);
        }

        public PlateCanonicalTrackDecision DecideAfterObservation(
            string latestRaw,
            bool isNewTrack, bool deferCommit)
        {
            if (EventEmitted)
            {
                return PlateCanonicalTrackDecision.Suppressed(
                    LockedCanonical ?? latestRaw,
                    latestRaw,
                    "same-active-vehicle-track",
                    ObservationCount);
            }

            string? canonical = TryResolveCanonical(out string reason);
            if (canonical == null)
            {
                return PlateCanonicalTrackDecision.Pending(
                    latestRaw,
                    reason,
                    ObservationCount,
                    isNewTrack);
            }

            LockedCanonical = canonical;
            EventEmitted = !deferCommit;
            PendingId = deferCommit ? Guid.NewGuid() : Guid.Empty;
            return PlateCanonicalTrackDecision.Accepted(
                canonical,
                latestRaw,
                isNewTrack ? "canonical-track-created" : "canonical-track-stabilized",
                ObservationCount,
                isNewTrack) with { ReservationId = PendingId };
        }

        private string? TryResolveCanonical(out string reason)
        {
            if (_votes == null)
            {
                // Non LLL-NNN formats retain their consensus text. They still
                // benefit from active-track suppression and leave/re-entry.
                reason = "non-six-character-consensus";
                return _representative;
            }

            var chars = new char[6];
            for (int index = 0; index < 6; index++)
            {
                if (!_votes[index].TryResolve(index, ObservationCount, out char value, out string positionReason))
                {
                    reason = $"position-{index}-{positionReason}";
                    return null;
                }

                chars[index] = value;
            }

            reason = "position-aware-canonical-stable";
            return new string(chars);
        }

        private static void AddPositionVotes(
            PositionVote vote,
            PlateObservation observation,
            int index)
        {
            char raw = observation.RawText[index];
            bool trusted = observation.AuthoritativeResolution || observation.TrustedIndices.Contains(index);

            if (index < 3)
            {
                if (char.IsLetter(raw))
                {
                    if (raw == 'O' && !trusted)
                    {
                        // An unresolved O in the alphabetic prefix is weak
                        // evidence because CRNN repeatedly confuses Q as O.
                        vote.Add('O', 0.65, directAnchor: true, trustedAnchor: false);
                        vote.Add('Q', 0.35, directAnchor: false, trustedAnchor: false);
                    }
                    else
                    {
                        double weight = trusted ? 2.50 : 1.00;
                        vote.Add(raw, weight, directAnchor: true, trustedAnchor: trusted);
                    }
                    return;
                }

                char? mapped = PrefixDigitToLetter(raw);
                if (mapped != null)
                    vote.Add(mapped.Value, 0.60, directAnchor: false, trustedAnchor: false);
                return;
            }

            if (char.IsDigit(raw))
            {
                double weight = observation.AuthoritativeResolution ? 2.50 : 1.00;
                vote.Add(raw, weight, directAnchor: true, trustedAnchor: observation.AuthoritativeResolution);
                return;
            }

            HashSet<char> alternatives = NumericAlternatives(raw);
            if (alternatives.Count == 1)
            {
                vote.Add(alternatives.Single(), 0.65, directAnchor: false, trustedAnchor: false);
            }
            else if (alternatives.Count > 1)
            {
                double splitWeight = 0.70 / alternatives.Count;
                foreach (char alternative in alternatives)
                    vote.Add(alternative, splitWeight, directAnchor: false, trustedAnchor: false);
            }
        }
    }

    private sealed class PositionVote
    {
        private readonly Dictionary<char, double> _weights = new();
        private readonly HashSet<char> _directAnchors = new();
        private readonly HashSet<char> _trustedAnchors = new();

        public void Add(char value, double weight, bool directAnchor, bool trustedAnchor)
        {
            _weights[value] = _weights.GetValueOrDefault(value) + weight;
            if (directAnchor) _directAnchors.Add(value);
            if (trustedAnchor) _trustedAnchors.Add(value);
        }

        public bool TryResolve(
            int index,
            int observationCount,
            out char value,
            out string reason)
        {
            value = default;
            reason = "no-votes";
            if (_weights.Count == 0)
                return false;

            var ordered = _weights
                .OrderByDescending(pair => pair.Value)
                .ThenBy(pair => pair.Key)
                .ToArray();

            KeyValuePair<char, double> top = ordered[0];
            double second = ordered.Length > 1 ? ordered[1].Value : 0;
            double margin = top.Value - second;
            bool direct = _directAnchors.Contains(top.Key);
            bool trusted = _trustedAnchors.Contains(top.Key);

            // Prefix O/Q must not be locked from one unresolved O. A trusted
            // glyph/registry decision can lock immediately; otherwise require
            // repeated consensus-level observations.
            if (index < 3 && (top.Key == 'O' || top.Key == 'Q'))
            {
                if (!trusted && observationCount < 2)
                {
                    reason = "o-q-needs-second-observation";
                    return false;
                }

                if (!direct || margin < 0.25)
                {
                    reason = "o-q-insufficient-margin";
                    return false;
                }
            }
            else
            {
                // A direct type-correct character is a strong anchor. A
                // one-to-one format mapping (A->4, G->6) is also acceptable,
                // but a split ambiguity such as S->{5,9} remains unresolved
                // until another read supplies a numeric anchor/margin.
                if (!direct && margin < 0.30)
                {
                    reason = "ambiguous-format-mapping";
                    return false;
                }

                if (top.Value < 0.60)
                {
                    reason = "insufficient-vote-weight";
                    return false;
                }
            }

            value = top.Key;
            reason = "resolved";
            return true;
        }
    }

    private sealed record PlateObservation(
        string RawText,
        bool IsThreeLetterThreeDigit,
        HashSet<int> TrustedIndices,
        bool AuthoritativeResolution)
    {
        public static PlateObservation Create(
            string raw,
            IReadOnlyCollection<int>? trustedIndices,
            bool authoritative)
        {
            var trusted = trustedIndices == null
                ? new HashSet<int>()
                : new HashSet<int>(trustedIndices.Where(index => index >= 0 && index < raw.Length));

            return new PlateObservation(
                raw,
                raw.Length == 6 && LooksLikeThreeLetterThreeDigitPlate(raw),
                trusted,
                authoritative);
        }
    }
}

public sealed record PlateCanonicalTrackDecision(
    PlateCanonicalTrackStatus Status,
    string? CanonicalPlate,
    string? RawCandidate,
    string Reason,
    int ObservationCount,
    bool IsNewTrack)
{
    public Guid ReservationId { get; init; }

    public static PlateCanonicalTrackDecision Pending(
        string raw,
        string reason,
        int count,
        bool isNewTrack) =>
        new(PlateCanonicalTrackStatus.Pending, null, raw, reason, count, isNewTrack);

    public static PlateCanonicalTrackDecision Accepted(
        string canonical,
        string raw,
        string reason,
        int count,
        bool isNewTrack) =>
        new(PlateCanonicalTrackStatus.AcceptedNewTrack, canonical, raw, reason, count, isNewTrack);

    public static PlateCanonicalTrackDecision Suppressed(
        string canonical,
        string raw,
        string reason,
        int count) =>
        new(PlateCanonicalTrackStatus.SuppressedActiveTrack, canonical, raw, reason, count, false);

    public static PlateCanonicalTrackDecision Rejected(string reason) =>
        new(PlateCanonicalTrackStatus.Rejected, null, null, reason, 0, false);
}

public enum PlateCanonicalTrackStatus
{
    Pending,
    AcceptedNewTrack,
    SuppressedActiveTrack,
    Rejected
}

public sealed record PlateTrackPresenceDecision(
    bool TrackEnded,
    string? CanonicalPlate,
    string Reason)
{
    public static PlateTrackPresenceDecision NoChange { get; } =
        new(false, null, "no-change");

    public static PlateTrackPresenceDecision Ended(string? canonical, string reason) =>
        new(true, canonical, reason);
}
