using System.Diagnostics;

namespace CampusGuard.Tests;

/// <summary>
/// TEST-1: the upper bound for every wait on a signal, task or condition that must arrive.
///
/// A green run never waits for this bound: each wait returns as soon as its signal
/// (a TaskCompletionSource, an event, a counter the code exposes) arrives. The bound only
/// limits how long a real hang takes to report. Under full-suite load the thread pool is
/// starved for seconds at a time (several tests block pool threads on purpose), so the
/// former 2-15 s bounds failed correct code. Windows that prove something does NOT
/// happen (a short TryTake or Wait expected to return false) keep their short values,
/// and simulated time stays on the fake clocks.
/// </summary>
internal static class TestWaits
{
    public static readonly TimeSpan Signal = TimeSpan.FromSeconds(30);

    /// <summary>Polls <paramref name="condition"/> every 5 ms until it holds (true) or <see cref="Signal"/> passes (false).</summary>
    public static bool Until(Func<bool> condition)
    {
        var waited = Stopwatch.StartNew();
        while (!condition())
        {
            if (waited.Elapsed > Signal) return false;
            Thread.Sleep(5);
        }
        return true;
    }
}
