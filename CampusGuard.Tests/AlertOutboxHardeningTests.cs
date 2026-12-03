using CampusGuard.Core.Domain.Entities;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.VisionWorker.Notifications;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

public class AlertOutboxHardeningTests
{
    private static NotificationRecord Record(DateTime now, string subject = "Critical alert") => new()
    {
        TimestampUtc = now,
        RuleKey = "BlacklistFace",
        Subject = subject,
        Channel = "Email",
        Status = "Pending",
        Recipients = "security@example.test",
        Body = "body",
        NextAttemptUtc = now,
        IdempotencyKey = AlertNotificationService.BuildIdempotencyKey("Email", "BlacklistFace", subject)
    };

    [Fact]
    public void Enqueue_DeduplicatesWithinCooldown()
    {
        var db = new MockFaceDatabase();
        var now = DateTime.UtcNow;
        var first = db.EnqueueNotification(Record(now), now.AddMinutes(-10));
        var duplicate = db.EnqueueNotification(Record(now.AddSeconds(1)), now.AddMinutes(-10));
        Assert.True(first.Created);
        Assert.False(duplicate.Created);
        Assert.Equal(first.NotificationId, duplicate.NotificationId);
    }

    [Fact]
    public void Enqueue_AllowsSameAlertAfterCompletedDeliveryAndCooldown()
    {
        var db = new MockFaceDatabase();
        var now = DateTime.UtcNow;

        var first = db.EnqueueNotification(
            Record(now.AddMinutes(-20)),
            now.AddMinutes(-30));
        Assert.True(first.Created);

        var claimed = db.TryClaimNotification(
            first.NotificationId,
            "worker-a",
            now.AddMinutes(-19),
            now.AddMinutes(-18));
        Assert.NotNull(claimed);

        claimed!.Status = "Sent";
        claimed.CompletedUtc = now.AddMinutes(-19);
        Assert.True(db.CompleteNotificationAttempt(
            claimed,
            "worker-a",
            Attempt(claimed, "worker-a", "Sent", claimed.CompletedUtc.Value)));

        Assert.True(db.EnqueueNotification(
            Record(now),
            now.AddMinutes(-10)).Created);
    }


    [Fact]
    public void Enqueue_DoesNotDuplicateAnOlderOutstandingDelivery()
    {
        var db = new MockFaceDatabase();
        var now = DateTime.UtcNow;
        var first = db.EnqueueNotification(Record(now.AddHours(-1)), now.AddHours(-2));
        var duplicate = db.EnqueueNotification(Record(now), now.AddMinutes(-10));
        Assert.True(first.Created);
        Assert.False(duplicate.Created);
        Assert.Equal(first.NotificationId, duplicate.NotificationId);
    }

    [Fact]
    public void ConcurrentEnqueue_CreatesExactlyOneRow()
    {
        var db = new MockFaceDatabase();
        var now = DateTime.UtcNow;
        var results = Enumerable.Range(0, 32)
            .AsParallel()
            .Select(_ => db.EnqueueNotification(Record(now), now.AddMinutes(-10)))
            .ToList();
        Assert.Single(results, r => r.Created);
        Assert.Single(results.Select(r => r.NotificationId).Distinct());
    }

    [Fact]
    public void Claim_IsExclusiveUntilLeaseExpires()
    {
        var db = new MockFaceDatabase();
        var now = DateTime.UtcNow;
        int id = db.EnqueueNotification(Record(now), now.AddMinutes(-10)).NotificationId;
        var first = db.TryClaimNotification(id, "worker-a", now, now.AddMinutes(2));
        var second = db.TryClaimNotification(id, "worker-b", now.AddSeconds(1), now.AddMinutes(2));
        Assert.NotNull(first);
        Assert.Null(second);
        Assert.Equal(1, first!.AttemptCount);
    }

    [Fact]
    public void ExpiredLease_IsRecoveredAndAttemptIsIncremented()
    {
        var db = new MockFaceDatabase();
        var now = DateTime.UtcNow;
        int id = db.EnqueueNotification(Record(now), now.AddMinutes(-10)).NotificationId;
        Assert.NotNull(db.TryClaimNotification(id, "dead-worker", now, now.AddSeconds(30)));
        var recovered = db.TryClaimNotification(id, "worker-b", now.AddMinutes(1), now.AddMinutes(3));
        Assert.NotNull(recovered);
        Assert.True(recovered!.LeaseRecovered);
        Assert.Equal(2, recovered.AttemptCount);
        Assert.Equal("worker-b", recovered.LeaseOwner);
    }

    [Fact]
    public void BatchClaims_DoNotOverlap()
    {
        var db = new MockFaceDatabase();
        var now = DateTime.UtcNow;
        for (int i = 0; i < 10; i++)
            db.EnqueueNotification(Record(now, "Alert " + i), now.AddMinutes(-10));
        var a = db.ClaimPendingNotifications(now, 6, "a", now.AddMinutes(2)).ToList();
        var b = db.ClaimPendingNotifications(now, 6, "b", now.AddMinutes(2)).ToList();
        Assert.Equal(6, a.Count);
        Assert.Equal(4, b.Count);
        Assert.Empty(a.Select(x => x.Id).Intersect(b.Select(x => x.Id)));
    }

    [Fact]
    public void Completion_RejectsWrongLeaseOwner()
    {
        var db = new MockFaceDatabase();
        var now = DateTime.UtcNow;
        int id = db.EnqueueNotification(Record(now), now.AddMinutes(-10)).NotificationId;
        var claimed = db.TryClaimNotification(id, "owner", now, now.AddMinutes(2))!;
        claimed.Status = "Sent";
        Assert.False(db.CompleteNotificationAttempt(
            claimed, "other", Attempt(claimed, "other", "Sent", now)));
    }

    [Fact]
    public void Completion_WritesAttemptAuditAndClearsLease()
    {
        var db = new MockFaceDatabase();
        var now = DateTime.UtcNow;
        int id = db.EnqueueNotification(Record(now), now.AddMinutes(-10)).NotificationId;
        var claimed = db.TryClaimNotification(id, "owner", now, now.AddMinutes(2))!;
        claimed.Status = "Sent";
        claimed.CompletedUtc = now.AddSeconds(1);
        Assert.True(db.CompleteNotificationAttempt(
            claimed, "owner", Attempt(claimed, "owner", "Sent", now.AddSeconds(1))));
        var stored = db.GetRecentNotifications(20).Single(n => n.Id == id);
        Assert.Equal("Sent", stored.Status);
        Assert.Null(stored.LeaseOwner);
        Assert.Null(stored.LeaseExpiresUtc);
        var audit = Assert.Single(db.GetNotificationAttempts(id, 10));
        Assert.Equal(1, audit.AttemptNumber);
        Assert.Equal("Sent", audit.Outcome);
    }

    [Theory]
    [InlineData("No recipients configured for this rule.")]
    [InlineData("Email channel is not configured")]
    [InlineData("550 5.1.1 mailbox unavailable")]
    [InlineData("Authentication failed: 5.7.8")]
    public void PermanentFailureClassifier_RecognizesNonRetryableErrors(string error)
    {
        Assert.True(AlertNotificationService.IsPermanentFailure(error));
    }

    [Theory]
    [InlineData("Connection timed out")]
    [InlineData("Service not available; try again later")]
    [InlineData("Temporary DNS failure")]
    public void PermanentFailureClassifier_LeavesTransientErrorsRetryable(string error)
    {
        Assert.False(AlertNotificationService.IsPermanentFailure(error));
    }

    [Fact]
    public void IdempotencyKey_IsStableAcrossWhitespaceAndCase()
    {
        string a = AlertNotificationService.BuildIdempotencyKey("Email", "BlacklistFace", "  Person   Detected ");
        string b = AlertNotificationService.BuildIdempotencyKey("email", "blacklistface", "person detected");
        Assert.Equal(a, b);
        Assert.Equal(64, a.Length);
    }

    [Fact]
    public void LeaseDuration_HasSafeMinimum()
    {
        var settings = new AlertSettings { DeliveryLeaseSeconds = 1 };
        Assert.Equal(TimeSpan.FromSeconds(30), AlertNotificationService.LeaseDuration(settings));
    }


    [Fact]
    public void Sqlite_OutboxRoundTripPersistsLeaseCompletionAndAudit()
    {
        string path = Path.Combine(Path.GetTempPath(), $"campusguard-p6a-{Guid.NewGuid():N}.db");
        try
        {
            using var db = new SqliteFaceDatabase(
                NullLogger<SqliteFaceDatabase>.Instance,
                path);
            var now = DateTime.UtcNow;
            int id = db.EnqueueNotification(Record(now), now.AddMinutes(-10)).NotificationId;
            var claimed = db.TryClaimNotification(id, "sqlite-worker", now, now.AddMinutes(2));
            Assert.NotNull(claimed);
            claimed!.Status = "Sent";
            claimed.CompletedUtc = now.AddSeconds(1);
            var attempt = Attempt(claimed, "sqlite-worker", "Sent", now.AddSeconds(1));
            Assert.True(db.CompleteNotificationAttempt(claimed, "sqlite-worker", attempt));
            var stored = db.GetRecentNotifications(20).Single(n => n.Id == id);
            Assert.Equal("Sent", stored.Status);
            Assert.Null(stored.LeaseOwner);
            Assert.Single(db.GetNotificationAttempts(id, 10));
        }
        finally
        {
            foreach (string suffix in new[] { "", "-wal", "-shm" })
            {
                try { File.Delete(path + suffix); } catch { }
            }
        }
    }

    private static NotificationDeliveryAttempt Attempt(
        NotificationRecord record, string worker, string outcome, DateTime completed) => new()
    {
        NotificationId = record.Id,
        AttemptNumber = record.AttemptCount,
        StartedUtc = record.LastAttemptUtc ?? completed,
        CompletedUtc = completed,
        WorkerId = worker,
        Outcome = outcome,
        LeaseRecovered = record.LeaseRecovered
    };
}
