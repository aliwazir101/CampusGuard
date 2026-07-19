using System.Collections.Concurrent;
using CampusGuard.Web.Configuration;
using Microsoft.Extensions.Options;

namespace CampusGuard.Web.Services;

/// <summary>
/// Per-ACCOUNT sliding-window login throttle. After MaxFailedLogins
/// failures for one username inside FailedLoginWindowMinutes, further
/// attempts for that username are blocked until the oldest failure ages
/// out of the window; a successful login clears the counter.
///
/// IN-MEMORY BY DESIGN (v1): CampusGuard runs as a single web process
/// on one box, so a process-local store is correct and avoids widening
/// IFaceDatabase across all three implementations for a counter. The
/// trade-off is documented and accepted: counters reset on app restart.
/// The audit trail still records every attempt permanently
/// (LoginFailed / LoginBlocked / LoginSucceeded), so forensics never
/// depend on this class.
///
/// Memory stays bounded under attack: each username keeps at most
/// MaxFailedLogins timestamps, and a periodic sweep drops usernames
/// whose failures have all aged out (random-username spraying cannot
/// grow the dictionary without bound).
/// </summary>
public class LoginThrottleService
{
    private readonly ConcurrentDictionary<string, List<DateTime>> _failures =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly AuthSecuritySettings _settings;
    private DateTime _nextSweepUtc = DateTime.MinValue;
    private readonly object _sweepLock = new();

    public LoginThrottleService(IOptions<AuthSecuritySettings> options)
    {
        _settings = options.Value;
    }

    /// <summary>
    /// True when this username is currently locked out; retryMinutes is
    /// the whole minutes (>= 1) until the oldest failure leaves the
    /// window and attempts are allowed again.
    /// </summary>
    public bool IsLockedOut(string username, out int retryMinutes)
    {
        retryMinutes = 0;
        if (!_failures.TryGetValue(Key(username), out var list))
            return false;

        DateTime now = DateTime.UtcNow;
        DateTime cutoff = now.AddMinutes(-_settings.FailedLoginWindowMinutes);

        lock (list)
        {
            list.RemoveAll(t => t < cutoff);
            if (list.Count < Math.Max(1, _settings.MaxFailedLogins))
                return false;

            DateTime freeAt = list[0].AddMinutes(_settings.FailedLoginWindowMinutes);
            retryMinutes = Math.Max(1, (int)Math.Ceiling((freeAt - now).TotalMinutes));
            return true;
        }
    }

    public void RecordFailure(string username)
    {
        DateTime now = DateTime.UtcNow;
        DateTime cutoff = now.AddMinutes(-_settings.FailedLoginWindowMinutes);
        var list = _failures.GetOrAdd(Key(username), _ => new List<DateTime>());

        lock (list)
        {
            list.RemoveAll(t => t < cutoff);
            // The lockout only ever needs MaxFailedLogins entries - keep
            // the oldest ones (they define when the account frees itself)
            // and ignore extra spam beyond the cap.
            if (list.Count < Math.Max(1, _settings.MaxFailedLogins))
                list.Add(now);
        }

        SweepIfDue(now, cutoff);
    }

    /// <summary>A successful login clears the account's counter.</summary>
    public void RecordSuccess(string username)
    {
        _failures.TryRemove(Key(username), out _);
    }

    private static string Key(string username) => (username ?? string.Empty).Trim();

    private void SweepIfDue(DateTime now, DateTime cutoff)
    {
        if (now < _nextSweepUtc) return;

        lock (_sweepLock)
        {
            if (now < _nextSweepUtc) return;
            _nextSweepUtc = now.AddMinutes(10);
        }

        foreach (var pair in _failures)
        {
            bool empty;
            lock (pair.Value)
            {
                pair.Value.RemoveAll(t => t < cutoff);
                empty = pair.Value.Count == 0;
            }
            if (empty)
                _failures.TryRemove(pair.Key, out _);
        }
    }
}

/// <summary>
/// Timing equalization for the login endpoint: when the USERNAME is
/// unknown the endpoint still burns one verification against this
/// throwaway hash, so an unknown username costs the same wall-clock
/// time as a wrong password and response timing cannot be used to
/// enumerate valid accounts.
/// </summary>
public static class LoginSecurity
{
    public static readonly string DummyPasswordHash =
        new Microsoft.AspNetCore.Identity.PasswordHasher<CampusGuard.Core.Domain.Entities.User>()
            .HashPassword(
                new CampusGuard.Core.Domain.Entities.User(),
                Guid.NewGuid().ToString("N"));
}
