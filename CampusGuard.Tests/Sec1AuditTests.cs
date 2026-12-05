using CampusGuard.Core.Application.Alerts;
using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Credentials.Commands;
using CampusGuard.Core.Application.Credentials.Queries;
using CampusGuard.Core.Application.Incidents;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.Infrastructure.Notifications;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CampusGuard.Tests;

/// <summary>
/// SEC-1 commit 1: every new audit action is written with its actor and
/// carries no secret; the trail is append-only and bounded identically in
/// all three databases.
/// </summary>
public class Sec1AuditTests
{
    private const string Secret = "S3cret-Value-Never-Logged";

    private static AuditEntry Latest(IFaceDatabase db, string action) =>
        db.GetRecentAuditEntries(500).First(a => a.Action == action);

    private static void AssertNoSecret(AuditEntry entry, params string[] secrets)
    {
        foreach (string secret in secrets.Append(Secret))
        {
            Assert.DoesNotContain(secret, entry.Username, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, entry.Target, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, entry.Details, StringComparison.Ordinal);
        }
    }

    private static int SeedRule(IFaceDatabase db, string recipients = "a@campus.test; b@campus.test") =>
        db.SaveAlertRule(new AlertRule
        {
            RuleKey = "SpoofAttempt",
            DisplayName = "Possible spoof",
            Enabled = true,
            Recipients = recipients,
            CooldownMinutes = 10
        });

    private static AlertRuleDto Dto(IFaceDatabase db, int id)
    {
        var r = db.GetAlertRules().Single(x => x.Id == id);
        return new AlertRuleDto(r.Id, r.RuleKey, r.DisplayName, r.Enabled, r.Recipients, r.CooldownMinutes, r.ThresholdMinutes);
    }

    [Fact]
    public async Task AlertRuleToggle_IsAuditedAsDisabledWithActor()
    {
        var db = new MockFaceDatabase();
        int id = SeedRule(db);

        await new SaveAlertRuleCommandHandler(db).Handle(
            new SaveAlertRuleCommand(Dto(db, id) with { Enabled = false }, "operator1"), CancellationToken.None);

        var entry = Latest(db, AuditActions.AlertRuleDisabled);
        Assert.Equal("operator1", entry.Username);
        Assert.Equal("SpoofAttempt", entry.Target);
        Assert.Equal("enabled: true -> false", entry.Details);
    }

    [Fact]
    public async Task AlertRuleEdit_RecordsRecipientCountNotAddresses()
    {
        var db = new MockFaceDatabase();
        int id = SeedRule(db);

        await new SaveAlertRuleCommandHandler(db).Handle(
            new SaveAlertRuleCommand(Dto(db, id) with { Recipients = "c@campus.test", CooldownMinutes = 30 }, "admin"),
            CancellationToken.None);

        var entry = Latest(db, AuditActions.AlertRuleUpdated);
        Assert.Contains("recipientCount: 2 -> 1", entry.Details);
        Assert.Contains("cooldownMinutes: 10 -> 30", entry.Details);
        AssertNoSecret(entry, "@campus.test");
    }

    [Fact]
    public async Task AlertRuleRecipientSwap_SameCount_IsStillRecorded()
    {
        var db = new MockFaceDatabase();
        int id = SeedRule(db, "a@campus.test");

        await new SaveAlertRuleCommandHandler(db).Handle(
            new SaveAlertRuleCommand(Dto(db, id) with { Recipients = "z@campus.test" }, "admin"), CancellationToken.None);

        var entry = Latest(db, AuditActions.AlertRuleUpdated);
        Assert.Equal("recipients: changed", entry.Details);
        AssertNoSecret(entry, "@campus.test");
    }

    [Fact]
    public async Task AlertAcknowledge_IsAuditedWithActor()
    {
        var db = new MockFaceDatabase();
        int alertId = db.SaveAlert(new Alert { AlertSource = "Main Gate", Message = "Unknown person", AlertLevel = "Warning" });

        Assert.True(await new AcknowledgeAlertCommandHandler(db).Handle(
            new AcknowledgeAlertCommand(alertId, "operator1"), CancellationToken.None));

        var entry = Latest(db, AuditActions.AlertAcknowledged);
        Assert.Equal("operator1", entry.Username);
        Assert.Equal($"alert #{alertId}", entry.Target);
    }

    private static int SeedUser(IFaceDatabase db, string role = "Operator") =>
        db.SaveUser(new User
        {
            Username = "op.one",
            DisplayName = "Op One",
            Role = role,
            IsActive = true,
            PasswordHash = "hash-before-" + Secret
        });

    private static User Copy(IFaceDatabase db, int id)
    {
        var u = db.GetUsers().Single(x => x.Id == id);
        return new User
        {
            Id = u.Id, Username = u.Username, DisplayName = u.DisplayName, Role = u.Role,
            IsActive = u.IsActive, MustChangePassword = u.MustChangePassword, PasswordHash = u.PasswordHash
        };
    }

    [Fact]
    public async Task RoleChange_IsAuditedAsUserRoleChangedWithBeforeAndAfter()
    {
        var db = new MockFaceDatabase();
        int id = SeedUser(db);
        var user = Copy(db, id);
        user.Role = "Viewer";

        await new SaveUserCommandHandler(db).Handle(new SaveUserCommand(user, "admin"), CancellationToken.None);

        var entry = Latest(db, AuditActions.UserRoleChanged);
        Assert.Equal("admin", entry.Username);
        Assert.Equal("op.one", entry.Target);
        Assert.Contains("role: Operator -> Viewer", entry.Details);
    }

    [Fact]
    public async Task Deactivation_IsAuditedAsUserDeactivated()
    {
        var db = new MockFaceDatabase();
        int id = SeedUser(db);
        var user = Copy(db, id);
        user.IsActive = false;

        await new SaveUserCommandHandler(db).Handle(new SaveUserCommand(user, "admin"), CancellationToken.None);

        Assert.Contains("active: true -> false", Latest(db, AuditActions.UserDeactivated).Details);
    }

    [Fact]
    public async Task PasswordHashChange_IsRecordedWithoutTheHash()
    {
        var db = new MockFaceDatabase();
        int id = SeedUser(db);
        var user = Copy(db, id);
        user.PasswordHash = "hash-after-" + Secret;

        await new SaveUserCommandHandler(db).Handle(new SaveUserCommand(user, "admin"), CancellationToken.None);

        var entry = Latest(db, "UserUpdated");
        Assert.Equal("password: changed", entry.Details);
        AssertNoSecret(entry, "hash-before", "hash-after");
    }

    [Fact]
    public async Task ScopeChange_ListsAddedAndRemovedCamerasAndPersons()
    {
        var db = new MockFaceDatabase();
        int id = SeedUser(db);
        var handler = new SaveUserScopeCommandHandler(db);
        await handler.Handle(new SaveUserScopeCommand(id, new[] { "Main Gate", "Library" }, new[] { 7 }, "admin"), CancellationToken.None);

        await handler.Handle(new SaveUserScopeCommand(id, new[] { "Main Gate", "Hostel A" }, new[] { 7, 9 }, "admin"), CancellationToken.None);

        var entry = Latest(db, "ScopeChanged");
        Assert.Equal("cameras +[Hostel A] -[Library]; persons +[9] -[]; now 2 camera(s), 2 person(s)", entry.Details);
    }

    [Fact]
    public async Task QrCredential_IsMaskedInAudit_RfidStaysReadable()
    {
        var db = new MockFaceDatabase();
        var handler = new SaveCredentialCommandHandler(db);
        var from = DateTime.UtcNow.AddDays(-1);
        var to = DateTime.UtcNow.AddDays(30);

        await handler.Handle(new SaveCredentialCommand(
            new CredentialDto(0, "QR-" + Secret, "QrCode", null, "", "Active", from, to, "", DateTime.UtcNow), "admin"),
            CancellationToken.None);
        var qr = Latest(db, "CredentialCreated");
        Assert.StartsWith("QrCode ***", qr.Target);
        AssertNoSecret(qr);

        await handler.Handle(new SaveCredentialCommand(
            new CredentialDto(0, "04A1B2C3", "RfidCard", null, "", "Active", from, to, "", DateTime.UtcNow), "admin"),
            CancellationToken.None);
        Assert.Equal("04A1B2C3", Latest(db, "CredentialCreated").Target);

        int qrId = db.GetCredentials().Single(c => c.Type == "QrCode").Id;
        await new DeleteCredentialCommandHandler(db).Handle(new DeleteCredentialCommand(qrId, "admin"), CancellationToken.None);
        AssertNoSecret(Latest(db, "CredentialDeleted"));
    }

    private sealed class HashingFiles : IIncidentEvidenceFileStore
    {
        public IncidentEvidenceFileInspection Inspect(string storageArea, string fileName, bool includeHash = true) =>
            new(true, 1234, new string('b', 64), DateTime.UtcNow);
    }

    private static int SeedIncident(IFaceDatabase db, string number) =>
        db.SaveIncident(new Incident
        {
            IncidentNumber = number,
            Title = "Case",
            Category = IncidentWorkflow.Other,
            Severity = IncidentWorkflow.High,
            Status = IncidentWorkflow.New
        });

    [Fact]
    public async Task EvidenceHoldRefresh_IsAudited()
    {
        var db = new MockFaceDatabase();
        int incidentId = SeedIncident(db, "INC-A1");
        db.SaveIncidentEvidence(new IncidentEvidence
        {
            IncidentId = incidentId, EvidenceType = "Clip", StorageArea = "Clips", FileName = "Cam_20260719_x.mp4",
            Status = IncidentEvidenceStatuses.Pending, HeldBy = "operator1", HoldReason = "Investigation", HeldUtc = DateTime.UtcNow
        });

        int changed = await new RefreshIncidentEvidenceCommandHandler(db, new HashingFiles()).Handle(
            new RefreshIncidentEvidenceCommand(incidentId, "operator1", "Operator"), CancellationToken.None);

        Assert.Equal(1, changed);
        var entry = Latest(db, AuditActions.EvidenceHoldRefreshed);
        Assert.Equal("operator1", entry.Username);
        Assert.Equal($"incident #{incidentId}", entry.Target);
    }

    [Fact]
    public async Task IncidentLink_IsAudited()
    {
        var db = new MockFaceDatabase();
        int incidentId = SeedIncident(db, "INC-A2");

        await new AddIncidentLinkCommandHandler(db).Handle(new AddIncidentLinkCommand(
            incidentId, IncidentLinkTypes.AccessLog, 42, "", "", "operator1", "Operator"), CancellationToken.None);

        var entry = Latest(db, AuditActions.IncidentLinked);
        Assert.Equal("operator1", entry.Username);
        Assert.Equal("INC-A2", entry.Target);
        Assert.Contains("reference=#42", entry.Details);
    }

    [Fact]
    public void LoginName_NeverKeepsTextThatMatchesNoAccount()
    {
        string recorded = AuditText.LoginName(Secret, accountExists: false);

        Assert.StartsWith("unknown#", recorded);
        Assert.Equal(12, recorded.Length);
        Assert.DoesNotContain(Secret, recorded);
        Assert.Equal(recorded, AuditText.LoginName("  " + Secret.ToUpperInvariant() + " ", accountExists: false));
        Assert.Equal("admin", AuditText.LoginName(" admin ", accountExists: true));
    }

    [Theory]
    [InlineData("ABCDEFGHIJ", "***GHIJ")]
    [InlineData("ABCDE", "***DE")]
    [InlineData("ABC", "***C")]
    [InlineData("A", "***")]
    [InlineData("", "***")]
    public void MaskTail_NeverKeepsMoreThanHalf(string value, string expected) =>
        Assert.Equal(expected, AuditText.MaskTail(value));

    private static void AssertBounded(IFaceDatabase db)
    {
        db.SaveAuditEntry(new AuditEntry
        {
            Username = new string('u', 500),
            Action = new string('a', 500),
            Target = new string('t', 5000),
            Details = new string('d', 5000)
        });

        var stored = db.GetRecentAuditEntries(1).Single();
        Assert.Equal(AuditText.MaxUsername, stored.Username.Length);
        Assert.Equal(AuditText.MaxAction, stored.Action.Length);
        Assert.Equal(AuditText.MaxTarget, stored.Target.Length);
        Assert.Equal(AuditText.MaxDetails, stored.Details.Length);
        Assert.EndsWith("...", stored.Details);
    }

    [Fact]
    public void AuditRows_AreBoundedIdentically_InSqliteAndMock()
    {
        AssertBounded(new MockFaceDatabase());

        string path = TestTempRoot.NewPath("sec1-audit-bounds", ".db");
        try
        {
            using var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, path);
            AssertBounded(db);
        }
        finally
        {
            TestTempRoot.TryDelete(path, includeSiblings: true);
        }
    }

    [Fact]
    public void Sqlite_AuditLogs_RefuseUpdateAndDelete()
    {
        string path = TestTempRoot.NewPath("sec1-audit-append-only", ".db");
        try
        {
            using (var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, path))
            {
                db.SaveAuditEntry(new AuditEntry { Username = "admin", Action = "UserCreated", Target = "x" });
            }

            using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
            connection.Open();
            foreach (string sql in new[]
                     {
                         "UPDATE AuditLogs SET Details = 'tampered';",
                         "DELETE FROM AuditLogs;"
                     })
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = sql;
                var ex = Assert.Throws<SqliteException>(() => cmd.ExecuteNonQuery());
                Assert.Contains("append-only", ex.Message);
            }

            using var count = connection.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM AuditLogs WHERE Details = 'tampered';";
            Assert.Equal(0L, (long)count.ExecuteScalar()!);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestTempRoot.TryDelete(path, includeSiblings: true);
        }
    }

    private sealed class NoNotifications : INotificationChannel
    {
        public string Name => "SEC-1 test transport";
        public bool IsConfigured => false;
        public Task<(bool Success, string? Error)> SendAsync(string recipients, string subject, string body) =>
            throw new InvalidOperationException("Test must not send notifications.");
    }

    [Fact]
    public void WorkerAlertRuleSeed_IsAuditedAsSystem()
    {
        string path = TestTempRoot.NewPath("sec1-audit-rule-seed", ".db");
        try
        {
            using var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, path);
            var service = new AlertNotificationService(
                NullLogger<AlertNotificationService>.Instance, db, new NoNotifications(), Options.Create(new AlertSettings()));

            Assert.True(service.IsRuleEnabled("SpoofAttempt"));

            var entry = Latest(db, AuditActions.AlertRulesSeeded);
            Assert.Equal("system", entry.Username);
            Assert.Contains("SpoofAttempt", entry.Target);
            Assert.Contains("rule(s) created with default settings", entry.Details);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestTempRoot.TryDelete(path, includeSiblings: true);
        }
    }

    private static string RepoFile(string relative)
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "CampusGuard.slnx")))
            current = current.Parent;
        Assert.NotNull(current);
        return File.ReadAllText(Path.Combine(current!.FullName, relative));
    }

    [Fact]
    public void Postgres_AuditSchema_MatchesSqlite_AndIsAppendOnly()
    {
        string pg = RepoFile(Path.Combine("CampusGuard.Infrastructure", "Persistence", "PostgreSqlFaceDatabase.cs"));

        foreach (string column in new[] { "Username", "Action", "Target", "Details" })
            Assert.Contains($"ALTER TABLE AuditLogs ALTER COLUMN {column} TYPE TEXT;", pg);
        Assert.Contains("BEFORE UPDATE OR DELETE ON AuditLogs", pg);
        Assert.DoesNotContain("Details VARCHAR(1000)", pg);
    }

    [Fact]
    public void WebEntryPoints_WriteTheNewAuditActions_AndNeverAuditTypedUnknownNames()
    {
        // SEC-1 3a moved sign-in, the password change and the seed into
        // Services/AccountPasswords.cs; the endpoints stay in Program.cs.
        string program = RepoFile(Path.Combine("CampusGuard.Web", "Program.cs"));
        string accounts = RepoFile(Path.Combine("CampusGuard.Web", "Services", "AccountPasswords.cs"));
        string signIn = program + accounts;
        string alerts = RepoFile(Path.Combine("CampusGuard.Web", "Components", "Pages", "Alerts.razor"));

        Assert.Contains("AuditActions.Logout", program);
        Assert.Contains("AuditActions.DefaultAdminSeeded", accounts);
        Assert.Contains("AuditText.LoginName(username, accountExists: false)", accounts);
        Assert.DoesNotContain("{ Username = username, Action = \"LoginFailed\", Details = \"unknown username\" }", signIn);
        Assert.DoesNotContain("{ Username = username, Action = \"LoginBlocked\"", signIn);
        Assert.Contains("AuditActions.PasswordChangeFailed", accounts);
        Assert.Contains("new AcknowledgeAlertCommand(alert.Id, actor.Username)", alerts);
        Assert.Contains("new SaveAlertRuleCommand(rule, actor.Username)", alerts);
    }
}
