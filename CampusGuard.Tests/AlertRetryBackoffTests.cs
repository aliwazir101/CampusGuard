using CampusGuard.Infrastructure.Notifications;

namespace CampusGuard.Tests;

/// <summary>
/// AlertNotificationService.BackoffFor is the pure retry-schedule math
/// behind the notification outbox: attempt N waits Base * 2^(N-1)
/// minutes, capped. These tests pin the doubling and the ceiling so a
/// stuck SMTP server can never produce a runaway or a zero-length wait.
/// </summary>
public class AlertRetryBackoffTests
{
    private static AlertSettings Settings(int baseMin = 2, int capMin = 60) => new()
    {
        RetryBaseBackoffMinutes = baseMin,
        RetryMaxBackoffMinutes = capMin
    };

    [Theory]
    [InlineData(1, 2)]   // 2 * 2^0
    [InlineData(2, 4)]   // 2 * 2^1
    [InlineData(3, 8)]   // 2 * 2^2
    [InlineData(4, 16)]  // 2 * 2^3
    [InlineData(5, 32)]  // 2 * 2^4
    public void BackoffFor_DoublesEachAttempt(int attempt, int expectedMinutes)
        => Assert.Equal(expectedMinutes,
            AlertNotificationService.BackoffFor(attempt, Settings()).TotalMinutes);

    [Fact]
    public void BackoffFor_IsCappedAtMax()
    {
        // 2 * 2^9 = 1024 minutes, well over the 60-minute ceiling.
        var backoff = AlertNotificationService.BackoffFor(10, Settings(2, 60));
        Assert.Equal(60, backoff.TotalMinutes);
    }

    [Fact]
    public void BackoffFor_HighAttemptDoesNotOverflow()
    {
        // Attempt numbers far beyond the retry cap must still clamp
        // cleanly rather than overflow the shift.
        var backoff = AlertNotificationService.BackoffFor(1000, Settings(2, 60));
        Assert.Equal(60, backoff.TotalMinutes);
    }

    [Fact]
    public void BackoffFor_TreatsNonPositiveBaseAsOneMinute()
    {
        var backoff = AlertNotificationService.BackoffFor(1, Settings(0, 60));
        Assert.Equal(1, backoff.TotalMinutes);
    }

    [Fact]
    public void BackoffFor_CapNeverBelowBase()
    {
        // A misconfigured cap lower than base must not produce a wait
        // shorter than one base step.
        var backoff = AlertNotificationService.BackoffFor(1, Settings(5, 1));
        Assert.Equal(5, backoff.TotalMinutes);
    }
}
