using OpenCvSharp;

namespace CampusGuard.VisionWorker.Pipeline;

/// <summary>
/// PERF-1 decode-once owner. One instance per processed frame holds the single
/// decoded Mat that detection, alignment, liveness, evidence and preview share
/// (before PERF-1 each of those stages decoded the JPEG again).
///
/// OWNERSHIP RULE (one rule, applied everywhere):
///   ProcessFrameAsync creates this with a <c>using</c> declaration, so the
///   Mat lives exactly as long as that call and is disposed when it returns,
///   after every awaited stage has completed. A stage receives the Mat only
///   inside a synchronous call or an awaited task, treats it as READ-ONLY and
///   must not keep a reference. Anything that draws on pixels (preview
///   overlays) works on its own clone; anything that runs in the background
///   (clip assembly, broadcasts, observation retries) never receives it.
/// </summary>
public sealed class DecodedFrame : IDisposable
{
    private readonly byte[] _jpeg;
    private readonly Func<byte[], Mat?> _decode;
    private Mat? _mat;
    private bool _attempted;

    public DecodedFrame(byte[] jpeg, Func<byte[], Mat?> decode)
    {
        _jpeg = jpeg;
        _decode = decode;
    }

    public bool IsDisposed { get; private set; }

    /// <summary>Decode attempts made so far (0 or 1; diagnostic for tests).</summary>
    public int DecodeAttempts { get; private set; }

    /// <summary>
    /// The decoded frame, decoded on first access and cached. Null when the
    /// bytes cannot be decoded; callers then treat their stage as failed,
    /// exactly as the per-stage decodes did before PERF-1.
    /// </summary>
    public Mat? Mat
    {
        get
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);

            if (!_attempted)
            {
                _attempted = true;
                DecodeAttempts++;
                Mat? decoded = _decode(_jpeg);
                if (decoded != null && decoded.Empty())
                {
                    decoded.Dispose();
                    decoded = null;
                }
                _mat = decoded;
            }

            return _mat;
        }
    }

    public void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        _mat?.Dispose();
        _mat = null;
    }
}
