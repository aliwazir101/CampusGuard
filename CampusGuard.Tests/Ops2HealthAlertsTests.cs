using System.Collections.Concurrent;
using CampusGuard.Core.Application.Alerts;
using CampusGuard.Core.Application.SystemHealth;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Notifications;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.Infrastructure.Security;
using CampusGuard.Web.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CampusGuard.Tests;

/// <summary>
/// OPS-2c: LastFrameUtc in all three databases, rule seeding (Worker seeds, Web
/// reads), one alert and one email per episode across processes, the outbox sweep in
/// two hosts sending once, the Web's Worker-stale watch, and the SMTP password file.
/// </summary>
public class Ops2HealthAlertsTests
{
    private const string Secret = "smtp-App-Password-Never-Logged";

    private sealed class CountingChannel : INotificationChannel
    {
        private int _sends;
        public ConcurrentQueue<string> Subjects { get; } = new();
        public int Sends => Volatile.Read(ref _sends);
        public string Name => "Email";
        public bool IsConfigured => true;

        public async Task<(bool Success, string? Error)> SendAsync(string recipients, string subject, string body)
        {
            Interlocked.Increment(ref _sends);
            Subjects.Enqueue(subject);
            await Task.Delay(50);
            return (true, null);
        }
    }

    private sealed class RecordingEventLog : IHealthEventLog
    {
        public ConcurrentQueue<(int Id, HealthEventLevel Level, string Message)> Entries { get; } = new();

        public void Write(int eventId, HealthEventLevel level, string message) =>
            Entries.Enqueue((eventId, level, message));
    }

    private static AlertNotificationService Alerts(IFaceDatabase db, INotificationChannel channel,
        AlertRuleSeeding seeding = AlertRuleSeeding.Seed, AlertSettings? settings = null) =>
        new(NullLogger<AlertNotificationService>.Instance, db, channel,
            Options.Create(settings ?? new AlertSettings { DefaultRecipients = "ops@campus.test" }), seeding);

    private static HealthAlertPublisher Publisher(IFaceDatabase db, AlertNotificationService alerts, IHealthEventLog log) =>
        new(db, alerts, log, NullLogger<HealthAlertPublisher>.Instance);

    private static SqliteFaceDatabase Sqlite(string path) =>
        new(NullLogger<SqliteFaceDatabase>.Instance, path);

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && waited.Elapsed < TestWaits.Signal)
            await Task.Delay(50);
    }

    // ---- LastFrameUtc ------------------------------------------------------------

    [Fact]
    public void Sqlite_LastFrameUtc_RoundTrips_AndANullSaveKeepsIt()
    {
        string path = TestTempRoot.NewPath("ops2c-lastframe", ".db");
        try
        {
            var frame = new DateTime(2026, 12, 5, 9, 58, 12, 345, DateTimeKind.Utc);
            using (var db = Sqlite(path))
            {
                db.SaveDeviceHealth(new DeviceHealth { DeviceId = "Main Gate", DeviceType = "Camera", IsOnline = true, LastFrameUtc = frame });
                db.SaveDeviceHealth(new DeviceHealth { DeviceId = "Main Gate", DeviceType = "Camera", IsOnline = false, Details = "Connection failed" });
            }

            using var reopened = Sqlite(path);
            var row = reopened.GetDeviceHealths().Single(h => h.DeviceId == "Main Gate");
            Assert.False(row.IsOnline);
            Assert.Equal(frame, row.LastFrameUtc!.Value.ToUniversalTime());
        }
        finally
        {
            TestTempRoot.TryDelete(path, includeSiblings: true);
        }
    }

    [Fact]
    public void Sqlite_ADatabaseFromBeforeOps2c_GetsTheLastFrameColumn()
    {
        string path = TestTempRoot.NewPath("ops2c-upgrade", ".db");
        try
        {
            using (var old = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
            {
                old.Open();
                using var cmd = old.CreateCommand();
                cmd.CommandText = "CREATE TABLE DeviceHealth (Id INTEGER PRIMARY KEY AUTOINCREMENT, DeviceId TEXT NOT NULL UNIQUE, " +
                                  "DeviceType TEXT NOT NULL, IsOnline INTEGER NOT NULL, Fps REAL NULL, Resolution TEXT NULL, LastSeenUtc TEXT NOT NULL);" +
                                  "INSERT INTO DeviceHealth (DeviceId, DeviceType, IsOnline, LastSeenUtc) VALUES ('ANPR', 'Camera', 1, '2026-12-01T00:00:00.0000000Z');";
                cmd.ExecuteNonQuery();
            }

            using var db = Sqlite(path);
            var row = db.GetDeviceHealths().Single(h => h.DeviceId == "ANPR");
            Assert.Null(row.LastFrameUtc);
            db.SaveDeviceHealth(new DeviceHealth { DeviceId = "ANPR", DeviceType = "Camera", IsOnline = true, LastFrameUtc = DateTime.UtcNow });
            Assert.NotNull(db.GetDeviceHealths().Single(h => h.DeviceId == "ANPR").LastFrameUtc);
        }
        finally
        {
            TestTempRoot.TryDelete(path, includeSiblings: true);
        }
    }

    [Fact]
    public void Mock_LastFrameUtc_RoundTrips_AndANullSaveKeepsIt()
    {
        var db = new MockFaceDatabase();
        var frame = DateTime.UtcNow.AddMinutes(-3);

        db.SaveDeviceHealth(new DeviceHealth { DeviceId = "ANPR", DeviceType = "Camera", IsOnline = true, LastFrameUtc = frame });
        db.SaveDeviceHealth(new DeviceHealth { DeviceId = "ANPR", DeviceType = "Camera", IsOnline = false });

        Assert.Equal(frame, db.GetDeviceHealths().Single(h => h.DeviceId == "ANPR").LastFrameUtc);
    }

    [Fact]
    public void Postgres_SchemaAndUpsert_CarryLastFrameUtc()
    {
        string source = File.ReadAllText(SourceFile("CampusGuard.Infrastructure", "Persistence", "PostgreSqlFaceDatabase.cs"));

        Assert.Contains("ALTER TABLE DeviceHealth ADD COLUMN IF NOT EXISTS LastFrameUtc TIMESTAMP WITH TIME ZONE NULL;", source);
        Assert.Contains("LastFrameUtc = COALESCE(EXCLUDED.LastFrameUtc, DeviceHealth.LastFrameUtc)", source);
        Assert.Contains("Details, LastSeenUtc, LastFrameUtc FROM DeviceHealth;", source);
    }

    // ---- Rule seeding ------------------------------------------------------------

    [Fact]
    public void Worker_SeedsTheHealthRules_OnAnEmptyAndOnAnOldDatabase_Once()
    {
        var empty = new MockFaceDatabase();
        var alerts = Alerts(empty, new CountingChannel());
        Assert.Equal(3, alerts.ThresholdMinutes(AlertNotificationService.RuleWorkerStale));
        var seeded = empty.GetAlertRules().ToList();
        Assert.Equal(6, seeded.Count);
        Assert.Equal(3, seeded.Single(r => r.RuleKey == "WorkerStale").ThresholdMinutes);
        Assert.Equal(5, seeded.Single(r => r.RuleKey == "DashboardUnreachable").ThresholdMinutes);

        // The pilot database: the four rules seeded before OPS-2c.
        var pilot = new MockFaceDatabase();
        foreach (string key in new[] { "BlacklistFace", "BlacklistPlate", "CameraOffline", "SpoofAttempt" })
            pilot.SaveAlertRule(new AlertRule { RuleKey = key, DisplayName = key, Enabled = true, CooldownMinutes = 10, ThresholdMinutes = key == "CameraOffline" ? 5 : 0 });
        Alerts(pilot, new CountingChannel()).IsRuleEnabled("WorkerStale");
        Alerts(pilot, new CountingChannel()).IsRuleEnabled("WorkerStale");

        var rules = pilot.GetAlertRules().ToList();
        Assert.Equal(6, rules.Count);
        Assert.Single(rules, r => r.RuleKey == "WorkerStale");
        Assert.Single(rules, r => r.RuleKey == "DashboardUnreachable");
    }

    [Fact]
    public void Web_NeverSeedsRules_AndUsesTheHealthDefaultsMeanwhile()
    {
        var db = new MockFaceDatabase();
        var web = Alerts(db, new CountingChannel(), AlertRuleSeeding.ReadOnly);

        Assert.True(web.IsRuleEnabled(AlertNotificationService.RuleWorkerStale));
        Assert.Equal(3, web.ThresholdMinutes(AlertNotificationService.RuleWorkerStale));
        Assert.Equal(5, web.CameraOfflineThresholdMinutes());
        Assert.False(web.IsRuleEnabled(AlertNotificationService.RuleBlacklistFace));
        Assert.Empty(db.GetAlertRules());
    }

    [Fact]
    public async Task ThresholdEdits_AreValidatedForAllThreeHealthRules()
    {
        var db = new MockFaceDatabase();
        Alerts(db, new CountingChannel()).IsRuleEnabled("WorkerStale");
        var rule = db.GetAlertRules().Single(r => r.RuleKey == "WorkerStale");
        AlertRuleDto Dto(int minutes) => new(rule.Id, rule.RuleKey, rule.DisplayName, rule.Enabled, rule.Recipients, rule.CooldownMinutes, minutes);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            new SaveAlertRuleCommandHandler(db).Handle(new SaveAlertRuleCommand(Dto(0), "admin"), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            new SaveAlertRuleCommandHandler(db).Handle(new SaveAlertRuleCommand(Dto(1441), "admin"), CancellationToken.None));
        await new SaveAlertRuleCommandHandler(db).Handle(new SaveAlertRuleCommand(Dto(1), "admin"), CancellationToken.None);

        Assert.Equal(1, db.GetAlertRules().Single(r => r.RuleKey == "WorkerStale").ThresholdMinutes);
    }

    // ---- One alert, one email per episode ----------------------------------------

    [Fact]
    public async Task Publisher_RaisesAnEpisodeOnce_AcrossARestart_AndRestoresItOnce()
    {
        var db = new MockFaceDatabase();
        var channel = new CountingChannel();
        var log = new RecordingEventLog();
        var episode = new HealthEpisode(HealthEpisodeKind.CameraOffline, "Main Gate", DateTime.UtcNow.AddMinutes(-6));

        var first = Publisher(db, Alerts(db, channel), log);
        Assert.True(first.RaiseOpened(episode, "Main Gate", "Camera 'Main Gate' offline: no frame.", "Camera offline: Main Gate"));
        Assert.False(first.RaiseOpened(episode, "Main Gate", "again", "again"));

        // A restarted process: memory is gone, the Alerts row and the outbox remain.
        var restarted = Publisher(db, Alerts(db, channel), log);
        Assert.True(restarted.WasRaised(episode));
        Assert.False(restarted.RaiseOpened(episode, "Main Gate", "again", "again"));
        Assert.True(restarted.RaiseRestored(episode, "Main Gate", "Camera 'Main Gate' restored.", "Camera restored: Main Gate"));
        Assert.False(Publisher(db, Alerts(db, channel), log).RaiseRestored(episode, "Main Gate", "again", "again"));
        await WaitForAsync(() => channel.Sends >= 2);
        await Task.Delay(200);

        var rows = db.GetRecentAlerts(50).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Single(rows, a => a.Message.EndsWith(HealthEpisode.Marker(episode.Key), StringComparison.Ordinal) && a.AlertLevel == "High");
        Assert.Single(rows, a => a.Message.EndsWith(HealthEpisode.Marker(episode.RestoredKey), StringComparison.Ordinal) && a.AlertLevel == "Low");
        Assert.All(rows, a => Assert.Null(a.AccessLogId));
        Assert.Equal(new[] { 1002, 1102 }, log.Entries.Select(e => e.Id));
        Assert.Equal(2, channel.Sends);
        Assert.Equal(2, db.GetRecentNotifications(20).Count());
    }

    [Fact]
    public void Publisher_ADisabledRule_RaisesNothing_AndNoRestoredWithoutAnOpening()
    {
        var db = new MockFaceDatabase();
        var log = new RecordingEventLog();
        var alerts = Alerts(db, new CountingChannel());
        alerts.IsRuleEnabled("DashboardUnreachable");
        var rule = db.GetAlertRules().Single(r => r.RuleKey == "DashboardUnreachable");
        rule.Enabled = false;
        db.SaveAlertRule(rule);
        var episode = new HealthEpisode(HealthEpisodeKind.DashboardUnreachable, "dashboard", DateTime.UtcNow.AddMinutes(-6));

        var publisher = Publisher(db, Alerts(db, new CountingChannel()), log);

        Assert.False(publisher.RaiseOpened(episode, "Dashboard", "down", "down"));
        Assert.False(publisher.RaiseRestored(episode, "Dashboard", "up", "up"));
        Assert.Empty(db.GetRecentAlerts(10));
        Assert.Empty(log.Entries);
    }

    [Fact]
    public async Task EpisodeEmail_IsDeduplicatedByTheOutbox_AcrossTwoHosts()
    {
        string path = TestTempRoot.NewPath("ops2c-episode", ".db");
        try
        {
            using var workerDb = Sqlite(path);
            using var webDb = Sqlite(path);
            var channel = new CountingChannel();
            var worker = Alerts(workerDb, channel);
            var web = Alerts(webDb, channel, AlertRuleSeeding.ReadOnly);
            var episode = new HealthEpisode(HealthEpisodeKind.WorkerStale, "vision-worker", DateTime.UtcNow.AddMinutes(-4));

            worker.NotifyEpisode(episode.RuleKey, episode.Key, episode.StartUtc, "Vision Worker not responding", "body");
            web.NotifyEpisode(episode.RuleKey, episode.Key, episode.StartUtc, "Vision Worker not responding", "body");
            web.NotifyEpisode(episode.RuleKey, episode.Key, episode.StartUtc, "Vision Worker not responding", "body");
            await WaitForAsync(() => channel.Sends >= 1);
            await Task.Delay(300);

            Assert.Equal(1, channel.Sends);
            Assert.Single(webDb.GetRecentNotifications(20));
        }
        finally
        {
            TestTempRoot.TryDelete(path, includeSiblings: true);
        }
    }

    [Fact]
    public async Task OutboxSweep_InBothHosts_SendsEachRowExactlyOnce()
    {
        string path = TestTempRoot.NewPath("ops2c-sweep", ".db");
        try
        {
            using var workerDb = Sqlite(path);
            using var webDb = Sqlite(path);
            var channel = new CountingChannel();
            var now = DateTime.UtcNow;
            for (int i = 0; i < 5; i++)
            {
                workerDb.EnqueueNotification(new NotificationRecord
                {
                    TimestampUtc = now,
                    RuleKey = "BlacklistFace",
                    Subject = $"queued {i}",
                    Channel = "Email",
                    Status = "Pending",
                    Recipients = "ops@campus.test",
                    Body = "body",
                    NextAttemptUtc = now.AddSeconds(-1),
                    IdempotencyKey = $"ops2c-sweep-{i}"
                }, now.AddMinutes(-10));
            }

            var sweeps = await Task.WhenAll(
                Task.Run(() => Alerts(workerDb, channel).ProcessRetryQueueAsync(CancellationToken.None)),
                Task.Run(() => Alerts(webDb, channel, AlertRuleSeeding.ReadOnly).ProcessRetryQueueAsync(CancellationToken.None)));

            Assert.Equal(5, sweeps.Sum());
            Assert.Equal(5, channel.Sends);
            Assert.Equal(5, channel.Subjects.Distinct().Count());
            Assert.All(webDb.GetRecentNotifications(20), n => Assert.Equal("Sent", n.Status));
        }
        finally
        {
            TestTempRoot.TryDelete(path, includeSiblings: true);
        }
    }

    // ---- The Web's Worker-stale watch --------------------------------------------

    [Fact]
    public async Task WebWatch_RaisesWorkerStaleOnce_AcrossAWebRestart_AndRestoresIt()
    {
        var db = new MockFaceDatabase();
        var channel = new CountingChannel();
        var log = new RecordingEventLog();
        var now = DateTime.UtcNow;
        db.SaveDeviceHealth(new DeviceHealth
        {
            DeviceId = SystemHealthDeviceIds.VisionWorker, DeviceType = "Service", IsOnline = true, LastSeenUtc = now.AddMinutes(-10)
        });
        HealthWatchService Watch() => new(db, Alerts(db, channel, AlertRuleSeeding.ReadOnly),
            Publisher(db, Alerts(db, channel, AlertRuleSeeding.ReadOnly), log), NullLogger<HealthWatchService>.Instance);

        var web = Watch();
        var first = web.EvaluateOnce(now);
        Assert.Equal("Vision Worker not responding", Assert.Single(first.Items).Title);
        Assert.Empty(db.GetRecentAlerts(10));            // seen for less than a minute

        web.EvaluateOnce(now.AddSeconds(61));
        var restarted = Watch();
        restarted.EvaluateOnce(now.AddSeconds(70));
        restarted.EvaluateOnce(now.AddSeconds(140));
        var raised = Assert.Single(db.GetRecentAlerts(10));
        Assert.Equal("Critical", raised.AlertLevel);
        Assert.Equal("Vision Worker", raised.AlertSource);
        Assert.StartsWith("Vision Worker not responding: no heartbeat since", raised.Message);

        db.SaveDeviceHealth(new DeviceHealth
        {
            DeviceId = SystemHealthDeviceIds.VisionWorker, DeviceType = "Service", IsOnline = true, LastSeenUtc = now.AddSeconds(150)
        });
        var healthy = restarted.EvaluateOnce(now.AddSeconds(155));
        restarted.EvaluateOnce(now.AddSeconds(170));
        await WaitForAsync(() => channel.Sends >= 2);

        Assert.Empty(healthy.Items);
        Assert.Equal(2, db.GetRecentAlerts(10).Count());
        Assert.Contains(db.GetRecentAlerts(10), a => a.Message.StartsWith("Vision Worker running again", StringComparison.Ordinal));
        Assert.Equal(new[] { 1001, 1101 }, log.Entries.Select(e => e.Id));
    }

    // ---- SMTP password file ------------------------------------------------------

    [Fact]
    public void ProtectedSecretFile_Write_RefusesAnExistingFile_UnlessReplacing()
    {
        string dir = TestTempRoot.NewDirectory("ops2c-secret");
        try
        {
            var provider = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(dir, "keys")));
            var file = new ProtectedSecretFile(provider, ProtectedSecretFile.SmtpPasswordPurpose);
            string path = Path.Combine(dir, "smtp", "smtp-password.dp");

            file.Write(path, "first", replace: false);
            Assert.Throws<IOException>(() => file.Write(path, "second", replace: false));
            Assert.Equal("first", file.Read(path, 1));
            file.Write(path, Secret, replace: true);

            Assert.Equal(Secret, file.Read(path, 1));
            Assert.StartsWith(ProtectedSecretFile.Prefix, File.ReadAllText(path));
            Assert.DoesNotContain(Secret, File.ReadAllText(path));
            Assert.Throws<InvalidDataException>(() => file.Read(path));   // the 43-character floor still applies by default
            Assert.Single(Directory.GetFiles(Path.Combine(dir, "smtp")));
        }
        finally
        {
            TestTempRoot.TryDelete(dir);
        }
    }

    [Fact]
    public void SmtpPasswordTool_WritesTheFile_FromStandardInput_NeverEchoesIt_AndRefusesToOverwrite()
    {
        string dir = TestTempRoot.NewDirectory("ops2c-smtptool");
        try
        {
            string keys = Path.Combine(dir, "keys");
            Directory.CreateDirectory(keys);
            string path = Path.Combine(dir, "secrets", "smtp", "smtp-password.dp");
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["DataProtection:KeyRingPath"] = keys })
                .Build();
            var output = new StringWriter();

            int written = SmtpPasswordFileTool.RunFromCommandLine(config, isProduction: true,
                new[] { "--set-smtp-password-file", path }, new StringReader(Secret + "\n"), output, NullLoggerFactory.Instance);
            int refused = SmtpPasswordFileTool.RunFromCommandLine(config, isProduction: true,
                new[] { "--set-smtp-password-file", path }, new StringReader("other\n"), output, NullLoggerFactory.Instance);
            int replaced = SmtpPasswordFileTool.RunFromCommandLine(config, isProduction: true,
                new[] { "--set-smtp-password-file", path, "--replace" }, new StringReader("other\n"), output, NullLoggerFactory.Instance);
            int empty = SmtpPasswordFileTool.RunFromCommandLine(config, isProduction: true,
                new[] { "--set-smtp-password-file", path, "--replace" }, new StringReader(""), output, NullLoggerFactory.Instance);
            int relative = SmtpPasswordFileTool.RunFromCommandLine(config, isProduction: true,
                new[] { "--set-smtp-password-file", "smtp.dp" }, new StringReader(Secret), output, NullLoggerFactory.Instance);

            Assert.Equal(0, written);
            Assert.Equal(2, refused);
            Assert.Equal(0, replaced);
            Assert.Equal(2, empty);
            Assert.Equal(2, relative);
            Assert.DoesNotContain(Secret, output.ToString());
            Assert.DoesNotContain("other", output.ToString());

            // The apps read it back with the same key ring.
            var provider = DataProtectionProvider.Create(new DirectoryInfo(keys), b => b.SetApplicationName(CampusGuardDataProtection.ApplicationName));
            Assert.Equal("other", new ProtectedSecretFile(provider, ProtectedSecretFile.SmtpPasswordPurpose).Read(path, 1));
            Assert.StartsWith(ProtectedSecretFile.Prefix, File.ReadAllText(path));
            Assert.True(SmtpPasswordFileTool.IsRequested(new[] { "--set-smtp-password-file=x" }));
            Assert.False(SmtpPasswordFileTool.IsRequested(new[] { "--reset-admin", "admin" }));
        }
        finally
        {
            TestTempRoot.TryDelete(dir);
        }
    }

    [Fact]
    public void SmtpPasswordTool_InProduction_RefusesWithoutAKeyRing()
    {
        string dir = TestTempRoot.NewDirectory("ops2c-smtpnokeys");
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
            var output = new StringWriter();

            int code = SmtpPasswordFileTool.RunFromCommandLine(config, isProduction: true,
                new[] { "--set-smtp-password-file", Path.Combine(dir, "smtp.dp") }, new StringReader(Secret), output, NullLoggerFactory.Instance);

            Assert.Equal(2, code);
            Assert.Contains("DataProtection:KeyRingPath must be set", output.ToString());
            Assert.False(File.Exists(Path.Combine(dir, "smtp.dp")));
        }
        finally
        {
            TestTempRoot.TryDelete(dir);
        }
    }

    [Fact]
    public async Task EmailChannel_AnUnreadablePasswordFile_FailsTransiently_WithoutTheValueOrANetworkCall()
    {
        var settings = new AlertSettings
        {
            Email = new EmailChannelSettings
            {
                Enabled = true, SmtpHost = "smtp.invalid", From = "alerts@campus.test", Username = "alerts@campus.test",
                Password = Secret, PasswordFile = Path.Combine(TestTempRoot.NewDirectory("ops2c-nofile"), "missing.dp")
            }
        };
        var provider = DataProtectionProvider.Create(new DirectoryInfo(TestTempRoot.NewDirectory("ops2c-keys")));
        var channel = new EmailNotificationChannel(Options.Create(settings), NullLogger<EmailNotificationChannel>.Instance, provider);

        var (ok, error) = await channel.SendAsync("ops@campus.test", "subject", "body");

        Assert.False(ok);
        Assert.Equal("SMTP password file (AlertSettings:Email:PasswordFile) could not be read: FileNotFoundException.", error);
        Assert.False(AlertNotificationService.IsPermanentFailure(error));
        Assert.DoesNotContain(Secret, error);
    }

    [Theory]
    [InlineData("", "http://localhost:5194/eventHub", "http://localhost:5194/healthz")]
    [InlineData(null, "https://dashboard.campus.test:8443/eventHub", "https://dashboard.campus.test:8443/healthz")]
    [InlineData("http://10.0.0.5:5194/healthz", "http://localhost:5194/eventHub", "http://10.0.0.5:5194/healthz")]
    [InlineData("", "", null)]
    [InlineData("not a url", "http://localhost:5194/eventHub", null)]
    [InlineData("", "ftp://localhost/eventHub", null)]
    public void DashboardWatch_HealthUrl_ComesFromTheSettingOrTheHubOrigin(string? configured, string hub, string? expected)
    {
        var url = CampusGuard.VisionWorker.HostedServices.DashboardWatchService.ResolveHealthUrl(configured, hub);

        Assert.Equal(expected, url?.ToString());
    }

    private static string SourceFile(params string[] parts)
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "CampusGuard.slnx")))
            current = current.Parent;
        Assert.NotNull(current);
        return Path.Combine(new[] { current!.FullName }.Concat(parts).ToArray());
    }
}
