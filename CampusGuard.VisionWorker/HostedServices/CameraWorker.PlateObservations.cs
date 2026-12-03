using System.Collections.Concurrent;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Application.Vehicles.Queries;
using Microsoft.Extensions.Logging;

namespace CampusGuard.VisionWorker.HostedServices;

public partial class CameraWorker
{
    private sealed class PendingPlateObservation(PlateObservation observation, AnprCameraState state,
        string scope, string runtimeKey, long epoch, string? subject)
    {
        public PlateObservation Observation = observation;
        public readonly AnprCameraState State = state;
        public readonly string Scope = scope, RuntimeKey = runtimeKey;
        public readonly long Epoch = epoch;
        public readonly string? Subject = subject;
        public bool NotificationPrepared;
        public int Attempts;
        public DateTime NextAttemptUtc;
        public string? FailureType;
        public DateTime? ExhaustedUtc;
        public long HistoryOrder;
    }
    private readonly ConcurrentDictionary<Guid, PendingPlateObservation> _pendingPlateObservations = new();
    // Short metadata-only budget lock, never inference, files, persistence or delivery.
    private readonly object _plateCapacitySync = new();
    private readonly Dictionary<string, int> _plateCapacity = new();
    private readonly Dictionary<Guid, string> _plateCapacityOwners = new();
    // Failure history is separate from active slots: most recent 64 per camera,
    // 1,024 overall. Eviction is explicit (safe metadata log + cumulative counter).
    private readonly Dictionary<Guid, PendingPlateObservation> _exhaustedPlateObservations = new();
    private long _plateHistoryOrder;
    private long _plateHistoryEvictions;
    public long PlateObservationHistoryEvictions => Interlocked.Read(ref _plateHistoryEvictions);
    public int ActivePlateObservationCount { get { lock (_plateCapacitySync) return _plateCapacityTotal; } }
    public int ExhaustedPlateObservationCount { get { lock (_plateCapacitySync) return _exhaustedPlateObservations.Count; } }
    private int _plateCapacityTotal;
    private long _plateCapacityRefusals;
    public long PlateObservationCapacityRefusals => Interlocked.Read(ref _plateCapacityRefusals);
    private bool TryReservePlateCapacity(string camera, Guid observationId)
    {
        lock (_plateCapacitySync)
        {
            if (_plateCapacityOwners.ContainsKey(observationId)) return false;
            int count = _plateCapacity.GetValueOrDefault(camera);
            if (count >= 64 || _plateCapacityTotal >= 1024)
            {
                Interlocked.Increment(ref _plateCapacityRefusals);
                return false; // no emitted/floor mutation; subsequent fresh candidates may retry
            }
            _plateCapacityOwners.Add(observationId, camera);
            _plateCapacity[camera] = count + 1; _plateCapacityTotal++; return true;
        }
    }
    private void ReleasePlateCapacity(Guid observationId)
    {
        lock (_plateCapacitySync)
        {
            if (!_plateCapacityOwners.Remove(observationId, out var camera)) return;
            int count = _plateCapacity[camera] - 1;
            if (count == 0) _plateCapacity.Remove(camera); else _plateCapacity[camera] = count;
            _plateCapacityTotal--;
        }
    }
    public sealed record PendingPlateObservationStatus(Guid ObservationId, string CameraKey, long Epoch,
        int Attempts, DateTime NextAttemptUtc, bool Exhausted, string? FailureType)
    {
        public DateTime? ExhaustedUtc { get; init; }
    }
    // Compatibility surface includes active work and the bounded exhausted history.
    public IReadOnlyList<PendingPlateObservationStatus> GetPendingPlateObservations()
    {
        lock (_plateCapacitySync)
            return _pendingPlateObservations.Values.Concat(_exhaustedPlateObservations.Values)
                .Select(p => new PendingPlateObservationStatus(p.Observation.ObservationId, p.RuntimeKey, p.Epoch,
                    p.Attempts, p.NextAttemptUtc, p.Attempts >= 8, p.FailureType) { ExhaustedUtc = p.ExhaustedUtc }).ToArray();
    }

    // Explicit operator/tool action only. Reacquire active capacity for the same
    // immutable observation; a new attempt object fences callbacks from older cycles.
    public bool ResumeExhaustedPlateObservation(Guid observationId)
    {
        PendingPlateObservation? pending;
        lock (_plateCapacitySync)
            if (!_exhaustedPlateObservations.TryGetValue(observationId, out pending)) return false;
        lock (pending.State.Sync)
        lock (_plateCapacitySync)
        {
            if (!_exhaustedPlateObservations.TryGetValue(observationId, out var current) ||
                !ReferenceEquals(current, pending) || !TryReservePlateCapacity(pending.RuntimeKey, observationId)) return false;
            var resumed = new PendingPlateObservation(pending.Observation, pending.State, pending.Scope,
                pending.RuntimeKey, pending.Epoch, pending.Subject)
            {
                NotificationPrepared = pending.NotificationPrepared,
                FailureType = pending.FailureType,
                NextAttemptUtc = _recognitionClock.GetUtcNow().UtcDateTime
            };
            _exhaustedPlateObservations.Remove(observationId);
            _pendingPlateObservations[observationId] = resumed;
            return true;
        }
    }

    private void ParkExhaustedPlateObservation(PendingPlateObservation pending, DateTime now)
    {
        var evicted = new List<PendingPlateObservation>();
        lock (_plateCapacitySync)
        {
            var key = pending.Observation.ObservationId;
            if (!_pendingPlateObservations.TryRemove(new KeyValuePair<Guid, PendingPlateObservation>(key, pending))) return;
            ReleasePlateCapacity(key);
            pending.ExhaustedUtc = now;
            pending.HistoryOrder = ++_plateHistoryOrder;
            _exhaustedPlateObservations.Add(key, pending);
            var cameraHistory = _exhaustedPlateObservations.Values.Where(p => p.RuntimeKey == pending.RuntimeKey)
                .OrderBy(p => p.HistoryOrder).ToArray();
            foreach (var old in cameraHistory.Take(Math.Max(0, cameraHistory.Length - 64)))
            {
                _exhaustedPlateObservations.Remove(old.Observation.ObservationId);
                evicted.Add(old);
            }
            while (_exhaustedPlateObservations.Count > 1024)
            {
                var old = _exhaustedPlateObservations.Values.MinBy(p => p.HistoryOrder)!;
                _exhaustedPlateObservations.Remove(old.Observation.ObservationId);
                evicted.Add(old);
            }
            Interlocked.Add(ref _plateHistoryEvictions, evicted.Count);
        }
        // No camera/plate text, recipients, evidence contents or credentials in this log.
        // Evicted envelopes cannot be resumed; their failure metadata remains in the
        // configured operational log, subject to its existing retention policy.
        foreach (var old in evicted)
            _logger.LogWarning("ANPR exhausted history evicted {ObservationId}: camera key {CameraKey}, epoch {Epoch}, attempts {Attempts}, exhausted at {ExhaustedUtc}, failure {FailureType}. Envelope no longer retained; history evictions {Evictions}.",
                old.Observation.ObservationId, old.RuntimeKey, old.Epoch, old.Attempts,
                old.ExhaustedUtc, old.FailureType, PlateObservationHistoryEvictions);
    }

    // Called under the SAME A3 camera lock for both initial application and retries.
    private void AttemptPlateObservation(PendingPlateObservation pending, DateTime now)
    {
        var key = pending.Observation.ObservationId;
        if (!_pendingPlateObservations.TryGetValue(key, out var current) || !ReferenceEquals(current, pending) ||
            pending.Attempts >= 8 || pending.NextAttemptUtc > now) return;
        pending.Attempts++;
        try
        {
            if (!pending.NotificationPrepared)
            {
                if (pending.Subject != null)
                    pending.Observation = pending.Observation with {
                        Notification = _alerts.PreparePlateNotification(pending.Subject, pending.Observation.AlertMessage!) };
                pending.NotificationPrepared = true;
            }
            int id = _database.SavePlateObservation(pending.Observation);
            if (id <= 0 || !CompletePlateObservation(pending))
                throw new IOException("Plate observation receipt unavailable.");
        }
        catch (Exception ex)
        {
            // Commit may have succeeded even though its response was lost.
            try { if (CompletePlateObservation(pending)) return; } catch { }
            pending.FailureType = ex.GetType().Name;
            pending.NextAttemptUtc = now.AddSeconds(Math.Min(300, 5 * Math.Pow(2, pending.Attempts - 1)));
            if (pending.Attempts >= 8) ParkExhaustedPlateObservation(pending, now);
            if (pending.Attempts is 1 or 8)
                _logger.LogWarning("ANPR observation {ObservationId} persistence {State}; attempt {Attempt}, failure {FailureType}. Active work or bounded failure history retained.",
                    key, pending.Attempts == 8 ? "exhausted" : "pending", pending.Attempts, pending.FailureType);
        }
    }
    private bool CompletePlateObservation(PendingPlateObservation pending)
    {
        var o = pending.Observation;
        if (!_pendingPlateObservations.TryGetValue(o.ObservationId, out var active) || !ReferenceEquals(active, pending)) return false;
        var receipt = _database.GetPlateObservationReceipt(o.ObservationId);
        if (receipt == null || receipt.PlateEventId <= 0) return false;
        if (receipt.PayloadHash != o.PayloadHash) throw new InvalidOperationException("Plate observation receipt mismatch.");
        // A committed historical observation survives retirement; its acknowledgement
        // cannot alter a replacement canonical track, camera session or epoch.
        bool current = !pending.State.Retired &&
            _cameraPipelines.TryGetValue(pending.RuntimeKey, out var session) &&
            session.Generation == pending.Epoch && ReferenceEquals(session.Anpr, pending.State) &&
            !session.Cancellation.IsCancellationRequested;
        if (current && pending.State._plateTrack.Acknowledge(pending.Scope, o.ObservationId))
            pending.State._plateGate.Commit(pending.Scope, o.PlateText, o.ObservedUtc);
        else pending.State._plateTrack.Release(pending.Scope, o.ObservationId);
        _pendingPlateObservations.TryRemove(o.ObservationId, out _);
        ReleasePlateCapacity(o.ObservationId);
        // Best-effort UI transport is not the durable record/delivery contract.
        try { _ = _broadcaster.BroadcastPlateEventAsync(new PlateEventDto(receipt.PlateEventId,
            o.ObservedUtc.ToLocalTime(), o.PlateText, o.CameraId, o.Score, o.Category, "Observed", o.ClipFile, o.Direction, "PassiveAnpr", o.CropFile, o.CropStatus ?? "Unrecorded")); }
        catch (Exception ex) { _logger.LogDebug("ANPR observation broadcast unavailable ({FailureType}).", ex.GetType().Name); }
        return true;
    }
    public Task RetryPendingPlateObservationsAsync(DateTime nowUtc, CancellationToken token)
    {
        foreach (var pending in _pendingPlateObservations.Values.Where(p => p.Attempts < 8 && p.NextAttemptUtc <= nowUtc)
            .OrderBy(p => p.NextAttemptUtc).Take(25))
        {
            token.ThrowIfCancellationRequested();
            lock (pending.State.Sync)
            {
                token.ThrowIfCancellationRequested();
                AttemptPlateObservation(pending, nowUtc);
            }
        }
        return Task.CompletedTask;
    }
    private async Task RunPlateObservationRetriesAsync(CancellationToken token)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), _recognitionClock);
            while (await timer.WaitForNextTickAsync(token))
                await RetryPendingPlateObservationsAsync(_recognitionClock.GetUtcNow().UtcDateTime, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
}
