using System;
using System.Threading;

namespace CampusGuard.Infrastructure.Hardware;

/// <summary>
/// Drains a live frame source on a dedicated thread and retains ONLY the newest
/// complete frame (RTSP backlog correction). Network cameras push frames at their
/// own rate (e.g. 15 fps) while recognition consumes far fewer; a plain sequential
/// Read() then returns ever-older frames from FFmpeg/socket buffers (measured
/// 6-14 s of backlog on the pilot main stream). This reader keeps capture draining
/// separate from consumer pacing:
///  - at most ONE retained frame plus the one currently being decoded (bounded memory);
///  - a replaced, never-consumed frame is disposed by the reader immediately;
///  - <see cref="TryTake"/> transfers ownership, so a frame is handed out at most once
///    and a consumer never re-processes a retained frame as if it were new;
///  - capture time is stamped when the native read returns (local decode time);
///  - after <see cref="Stop"/> nothing is published again; a frame that arrives late
///    from an in-flight native read is disposed, never published.
///
/// Stall detection (review finding F1). Decode time is NOT source freshness: on a
/// half-open connection (socket open, no data) the FFMPEG backend blocks inside
/// VideoCapture.Read for ~30 s (OpenCV's own interrupt callback; measured 30.0-30.15 s
/// on the pilot build, FFmpeg 4.4.6) and then returns TRUE with an OLD buffered
/// picture, so "read returned false" never fires and a stale frame would otherwise
/// be stamped with the current time. The reader therefore:
///  - measures how long every native read blocks and discards any frame whose read
///    blocked for at least <see cref="StallTimeout"/> (it is buffered history, not a
///    fresh observation);
///  - latches <see cref="IsStalled"/> as soon as an in-flight read has been blocked
///    for <see cref="StallTimeout"/> or no frame has been published for that long
///    (evaluated by the clock, not by the native call returning), so the owner can
///    retire it and reconnect; a stalled reader never publishes again;
///  - never inspects pixel content - a stationary scene legitimately repeats frames.
/// Native-call limit: the read delegate cannot be interrupted and no configuration
/// option is relied on to bound it (the FFmpeg 'timeout'/'stimeout' options did not
    /// shorten the approximately 30 s reads in that experiment). Stop() only signals; the reader thread
/// exits after the in-flight call returns and THEN invokes the release callback on
/// its own thread, so the native source is never released underneath a running read.
/// The owner bounds how many retired-but-still-blocked readers may exist.
/// </summary>
public sealed class LatestFrameReader<TFrame> where TFrame : class, IDisposable
{
    public static readonly TimeSpan DefaultStallTimeout = TimeSpan.FromSeconds(5);

    private readonly Func<TFrame?> _read;
    private readonly Action _releaseSource;
    private readonly Func<DateTime> _utcNow;
    private readonly Func<long> _monotonicMs;
    private readonly int _failureBackoffMs;
    private readonly object _gate = new();
    private readonly ManualResetEventSlim _exited = new(false);
    private Thread? _thread;

    private TFrame? _slot;
    private long _slotSequence;
    private DateTime _slotCapturedUtc;
    private bool _stopRequested;
    private bool _faulted;
    private bool _stalled;
    private string? _stallReason;
    // Stall timing uses a monotonic millisecond source (not the wall clock that
    // stamps frames), so clock adjustments cannot fake or hide a stall.
    private long? _inFlightSinceMs;
    private long _lastProgressMs;

    private long _published;
    private long _replaced;
    private long _taken;
    private long _readFailures;
    private long _discardedAfterStop;
    private long _staleDiscarded;
    private int _sourceReleased;

    public LatestFrameReader(Func<TFrame?> read, Action releaseSource, Func<DateTime>? utcNow = null,
        int failureBackoffMs = 20, TimeSpan? stallTimeout = null, Func<long>? monotonicMs = null)
    {
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _releaseSource = releaseSource ?? throw new ArgumentNullException(nameof(releaseSource));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _monotonicMs = monotonicMs ?? (() => Environment.TickCount64);
        _failureBackoffMs = Math.Max(1, failureBackoffMs);
        StallTimeout = stallTimeout is { } t && t > TimeSpan.Zero ? t : DefaultStallTimeout;
    }

    /// <summary>A native read blocked this long, or no frame for this long, marks the reader stalled.</summary>
    public TimeSpan StallTimeout { get; }

    /// <summary>Frames decoded and published into the slot.</summary>
    public long Published => Interlocked.Read(ref _published);
    /// <summary>Published frames replaced before any consumer took them (stale frames skipped).</summary>
    public long Replaced => Interlocked.Read(ref _replaced);
    /// <summary>Frames handed to consumers (each at most once).</summary>
    public long Taken => Interlocked.Read(ref _taken);
    public long ReadFailures => Interlocked.Read(ref _readFailures);
    /// <summary>Frames returned by an in-flight native read after Stop(); disposed, never published.</summary>
    public long DiscardedAfterStop => Interlocked.Read(ref _discardedAfterStop);
    /// <summary>Frames whose native read blocked for StallTimeout or longer (buffered history); disposed, never published.</summary>
    public long StaleDiscarded => Interlocked.Read(ref _staleDiscarded);
    public bool SourceReleased => Volatile.Read(ref _sourceReleased) == 1;

    /// <summary>True while the reader accepts frames: started, not stopped, not faulted, not stalled.</summary>
    public bool IsRunning
    {
        get { lock (_gate) return _thread != null && !_stopRequested && !_faulted && !_exited.IsSet && !EvaluateStallLocked(); }
    }

    public bool IsFaulted
    {
        get { lock (_gate) return _faulted; }
    }

    /// <summary>
    /// True once the source stopped delivering: an in-flight native read blocked for
    /// StallTimeout, or no frame was published for StallTimeout. Latched for the life
    /// of this reader; evaluated against the clock so it fires while the native call
    /// is still blocked.
    /// </summary>
    public bool IsStalled
    {
        get { lock (_gate) return EvaluateStallLocked(); }
    }

    public string? StallReason
    {
        get { lock (_gate) return _stallReason; }
    }

    /// <summary>Milliseconds the current native read has been blocked (0 when none is in flight).</summary>
    public double InFlightReadMs
    {
        get { lock (_gate) return _inFlightSinceMs is long t ? Math.Max(0, _monotonicMs() - t) : 0; }
    }

    public void Start(string threadName)
    {
        lock (_gate)
        {
            if (_thread != null) throw new InvalidOperationException("Reader already started.");
            if (_stopRequested) throw new InvalidOperationException("Reader already stopped.");
            _lastProgressMs = _monotonicMs();
            _thread = new Thread(Run) { IsBackground = true, Name = threadName };
            _thread.Start();
        }
    }

    /// <summary>
    /// Takes ownership of the newest frame not yet handed out, waiting up to
    /// <paramref name="wait"/> for one. Returns false on timeout, stop, fault or stall.
    /// The caller must dispose the returned frame.
    /// </summary>
    public bool TryTake(TimeSpan wait, out TFrame? frame, out long sequence, out DateTime capturedUtc)
    {
        frame = null; sequence = 0; capturedUtc = default;
        long deadline = Environment.TickCount64 + (long)Math.Max(0, wait.TotalMilliseconds);
        lock (_gate)
        {
            while (_slot == null && !_stopRequested && !_faulted && !EvaluateStallLocked())
            {
                long remaining = deadline - Environment.TickCount64;
                if (remaining <= 0) return false;
                // Wake periodically so a stall latches by the clock even while the
                // native read is still blocked and nobody else polls the reader.
                Monitor.Wait(_gate, (int)Math.Min(remaining, 250));
            }
            if (_slot == null || _stopRequested || _stalled) return false;
            frame = _slot;
            sequence = _slotSequence;
            capturedUtc = _slotCapturedUtc;
            _slot = null;
            _taken++;
            return true;
        }
    }

    /// <summary>
    /// Signals the reader to stop. Never blocks on the native read and never
    /// disposes the source itself; the retained frame is disposed here.
    /// </summary>
    public void Stop()
    {
        lock (_gate)
        {
            _stopRequested = true;
            _slot?.Dispose();
            _slot = null;
            Monitor.PulseAll(_gate);
        }
        if (_thread == null) ReleaseOnce();
    }

    /// <summary>Waits for the reader thread to exit (source released). Returns false on timeout.</summary>
    public bool WaitForExit(TimeSpan timeout) => _thread == null || _exited.Wait(timeout);

    /// <summary>True once the reader thread has exited (or it was never started).</summary>
    public bool HasExited => _thread == null || _exited.IsSet;

    // Must be called under _gate. Latches _stalled from the clock.
    private bool EvaluateStallLocked()
    {
        if (_stalled) return true;
        if (_thread == null || _stopRequested || _faulted || _exited.IsSet) return false;
        long now = _monotonicMs();
        long limit = (long)StallTimeout.TotalMilliseconds;
        if (_inFlightSinceMs is long inFlight && now - inFlight >= limit)
            return LatchStallLocked($"native read blocked for {(now - inFlight) / 1000.0:F1} s (stall timeout {StallTimeout.TotalSeconds:F0} s)");
        if (now - _lastProgressMs >= limit)
            return LatchStallLocked($"no frame for {(now - _lastProgressMs) / 1000.0:F1} s (stall timeout {StallTimeout.TotalSeconds:F0} s)");
        return false;
    }

    private bool LatchStallLocked(string reason)
    {
        _stalled = true;
        _stallReason ??= reason;
        _slot?.Dispose();
        _slot = null;
        Monitor.PulseAll(_gate);
        return true;
    }

    private void Run()
    {
        try
        {
            while (true)
            {
                long readStartMs;
                lock (_gate)
                {
                    if (_stopRequested || _stalled) break;
                    readStartMs = _monotonicMs();
                    _inFlightSinceMs = readStartMs;
                }

                TFrame? frame;
                try
                {
                    frame = _read();
                }
                catch
                {
                    lock (_gate) { _inFlightSinceMs = null; _faulted = true; Monitor.PulseAll(_gate); }
                    break;
                }

                long returnedMs = _monotonicMs();
                TimeSpan blocked = TimeSpan.FromMilliseconds(Math.Max(0, returnedMs - readStartMs));

                if (frame == null)
                {
                    Interlocked.Increment(ref _readFailures);
                    lock (_gate)
                    {
                        _inFlightSinceMs = null;
                        if (_stopRequested || EvaluateStallLocked()) break;
                    }
                    Thread.Sleep(_failureBackoffMs);
                    continue;
                }

                lock (_gate)
                {
                    _inFlightSinceMs = null;
                    if (_stalled || blocked >= StallTimeout)
                    {
                        // Buffered history released after a stall - not a fresh observation
                        // (counted as stale even when the owner already stopped the reader).
                        frame.Dispose();
                        _staleDiscarded++;
                        LatchStallLocked($"native read blocked for {blocked.TotalSeconds:F1} s and returned a buffered frame (stall timeout {StallTimeout.TotalSeconds:F0} s)");
                        break;
                    }
                    if (_stopRequested)
                    {
                        frame.Dispose();
                        _discardedAfterStop++;
                        break;
                    }
                    if (_slot != null)
                    {
                        _slot.Dispose();
                        _replaced++;
                    }
                    _slot = frame;
                    _slotSequence = ++_published;
                    _slotCapturedUtc = _utcNow();   // local decode time (one clock call per published frame)
                    _lastProgressMs = returnedMs;
                    Monitor.PulseAll(_gate);
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                _inFlightSinceMs = null;
                _slot?.Dispose();
                _slot = null;
                Monitor.PulseAll(_gate);
            }
            ReleaseOnce();
            _exited.Set();
        }
    }

    private void ReleaseOnce()
    {
        if (Interlocked.Exchange(ref _sourceReleased, 1) != 0) return;
        try { _releaseSource(); } catch { /* best effort: native release must not crash the reader thread */ }
    }
}
