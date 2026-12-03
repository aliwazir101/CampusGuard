using System.Collections.Concurrent;
using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.VisionWorker.Pipeline;
using Microsoft.Extensions.Logging;

namespace CampusGuard.VisionWorker.HostedServices;

public partial class CameraWorker
{
    private sealed class PendingObservation(RecognitionEventReservation reservation, RecordAccessEventCommand command)
    {
        public RecognitionEventReservation Reservation { get; } = reservation;
        public RecordAccessEventCommand Command { get; } = command;
        public int InFlight;
        public int Attempts;
        public DateTime NextAttemptUtc;
    }

    // The stabilizer caps unacknowledged reservations at 64 per camera,
    // including retired epochs. Entries contain metadata, never frame bytes.
    private readonly ConcurrentDictionary<Guid, PendingObservation> _pendingObservations = new();
    public int PendingRecognitionObservationCount => _pendingObservations.Count;
    public sealed record PendingObservationStatus(Guid EventId, string CameraKey, long Epoch, int Attempts, DateTime NextAttemptUtc, bool InFlight);
    public IReadOnlyList<PendingObservationStatus> GetPendingRecognitionObservations() => _pendingObservations.Values
        .Select(p => new PendingObservationStatus(p.Reservation.Id, p.Reservation.CameraKey, p.Reservation.Epoch,
            p.Attempts, p.NextAttemptUtc, Volatile.Read(ref p.InFlight) != 0)).ToArray();


    private async Task<AccessLog?> PersistRecognitionObservationAsync(RecognitionEventReservation reservation,
        CameraFrameTask task, long coverageRevision, RecordAccessEventCommand command, CancellationToken token)
    {
        // Capture only immutable metadata, never the frame/image buffer.
        string? runtimeKey = task.RuntimeKey;
        long generation = task.PipelineGeneration;
        var context = new RecognitionObservationContext(reservation.Id, reservation.ObservedUtc, () =>
        {
            var health = _gallery.Health;
            return !token.IsCancellationRequested && _stabilizer.IsReservationCurrent(reservation) &&
                (string.IsNullOrWhiteSpace(runtimeKey) || (_cameraPipelines.TryGetValue(runtimeKey, out var pipeline) && pipeline.Generation == generation)) &&
                (!_recognitionActive || (!_galleryLoadFailed && health.CanMatch && health.CoverageRevision == coverageRevision));
        });
        var pending = new PendingObservation(reservation, command with { Recognition = context });
        if (!_pendingObservations.TryAdd(reservation.Id, pending)) return null;
        return await AttemptRecognitionObservationAsync(pending, _recognitionClock.GetUtcNow().UtcDateTime, token);
    }

    private async Task<AccessLog?> AttemptRecognitionObservationAsync(PendingObservation pending, DateTime now, CancellationToken token)
    {
        if (Interlocked.CompareExchange(ref pending.InFlight, 1, 0) != 0) return null;
        try
        {
            if (!_pendingObservations.TryGetValue(pending.Reservation.Id, out var current) || !ReferenceEquals(current, pending) ||
                (pending.Attempts > 0 && pending.NextAttemptUtc > now)) return null;
            token.ThrowIfCancellationRequested();
            pending.Command.Recognition!.IsRetry = pending.Attempts > 0;
            pending.Attempts = Math.Min(pending.Attempts + 1, int.MaxValue - 1);
            try
            {
                var result = await _mediator.Send(pending.Command, token);
                if (result.Id <= 0) throw new IOException("Observation persistence did not succeed.");
                return CompleteRecognitionObservation(pending)
                    ?? throw new IOException("Observation commit receipt is unavailable.");
            }
            catch (Exception ex)
            {
                // A transport/handler failure may follow a successful commit.
                // Reconcile by stable key before retrying any persistence work.
                try
                {
                    var committed = CompleteRecognitionObservation(pending);
                    if (committed != null) return committed;
                }
                catch { /* storage may also be unavailable; keep the same key */ }
                pending.NextAttemptUtc = now.Add(ObservationAlertIntent.Backoff(pending.Attempts));
                if (pending.Attempts == 1)
                    _logger.LogWarning("Recognition observation {EventId} awaits persistence ({FailureType}); evidence retained in bounded retry memory.",
                        pending.Reservation.Id, ex.GetType().Name);
                if (ex is OperationCanceledException && token.IsCancellationRequested) throw;
                return null;
            }
        }
        finally { Volatile.Write(ref pending.InFlight, 0); }
    }

    private AccessLog? CompleteRecognitionObservation(PendingObservation pending)
    {
        var row = _database.GetRecognitionObservation(pending.Reservation.Id);
        if (row == null || row.Id <= 0) return null;
        bool current = pending.Command.Recognition!.IsCurrent();
        if (pending.Command.Recognition.IsRetry || !current)
            _database.RevokeRecognitionObservationAuthority(pending.Reservation.Id);
        if (current) _stabilizer.AcknowledgeEvent(pending.Reservation);
        else _stabilizer.ReleaseEvent(pending.Reservation, invalidateEvidence: true);
        _pendingObservations.TryRemove(pending.Reservation.Id, out _);
        if (pending.Attempts > 1)
            _logger.LogInformation("Recognition observation {EventId} persistence recovered.", pending.Reservation.Id);
        return row;
    }

    // Same sweep used by normal runtime maintenance and isolated deterministic tests.
    // Historical retries never run detection, PAD, snapshot creation or enrollment.
    public async Task RetryPendingRecognitionObservationsAsync(DateTime nowUtc, CancellationToken token)
    {
        foreach (var pending in _pendingObservations.Values.Where(p => p.NextAttemptUtc <= nowUtc).OrderBy(p => p.NextAttemptUtc).Take(25))
        {
            token.ThrowIfCancellationRequested();
            await AttemptRecognitionObservationAsync(pending, nowUtc, token);
        }
    }

    private async Task RunRecognitionObservationRetriesAsync(CancellationToken token)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), _recognitionClock);
            while (await timer.WaitForNextTickAsync(token))
                await RetryPendingRecognitionObservationsAsync(_recognitionClock.GetUtcNow().UtcDateTime, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
}
