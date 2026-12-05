using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Infrastructure.Persistence;
using CampusGuard.Web.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

/// <summary>
/// OPS-2b2: the offline administrator password reset (CampusGuard.Web.exe
/// --reset-admin, driven by deploy\Reset-AdminPassword.ps1). Every database is a
/// pre-SEC-1 SQLite file under TestTempRoot (the Users, AuditLogs and Cameras
/// tables as release 17b0ae9 created them), which the reset upgrades additively
/// like a first start. Passwords are generated here and never reach the output.
/// </summary>
public sealed class Ops2AdminResetTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);
    private const string Operator = @"TEST\operator on TESTBOX";

    // ---- The reset ---------------------------------------------------------

    [Fact]
    public void Reset_AnActiveAdmin_OnAPreSec1Database_SetsAOneTimePassword_AndTouchesNoOtherAccount()
    {
        using var fx = new PreSec1Database(("admin", "Admin", true), ("chief", "Admin", true), ("op1", "Operator", true));
        string file = fx.NewFilePath();
        using var db = fx.Open();

        var outcome = AdminPasswordReset.Reset(db, "chief", file, Operator, Now);

        Assert.True(outcome.ExitCode == AdminPasswordReset.Succeeded, outcome.Message);
        string password = ReadPassword(file, "chief");
        Assert.Equal(AdminPasswordReset.PasswordLength, password.Length);
        Assert.Null(PasswordPolicy.Validate(password, "chief"));
        Assert.Equal(
            $"Admin 'chief' (Id 2): password reset. One-time password written to {file} (readable only by this Windows " +
            "account and SYSTEM). It must be changed at the next sign-in; the account's existing sessions end at their next request.",
            outcome.Message);

        var chief = db.GetUserByUsername("chief")!;
        Assert.True(Verifies(chief, password));
        Assert.False(Verifies(chief, fx.Passwords["chief"]));
        Assert.True(chief.MustChangePassword);
        Assert.True(chief.IsActive);
        Assert.Equal(AccessControl.Admin, chief.Role);
        // A new hash is a new password stamp: every session of the account ends.
        Assert.NotEqual(AccountSession.PasswordStamp(fx.Hashes["chief"]), AccountSession.PasswordStamp(chief.PasswordHash));

        foreach (string other in new[] { "admin", "op1" })
        {
            var user = db.GetUserByUsername(other)!;
            Assert.Equal(fx.Hashes[other], user.PasswordHash);
            Assert.False(user.MustChangePassword);
        }

        var audit = Assert.Single(db.GetRecentAuditEntries(100), e => e.Action == AuditActions.AdminPasswordReset);
        Assert.Equal("system", audit.Username);
        Assert.Equal("chief", audit.Target);
        Assert.Equal(
            $"password reset by Reset-AdminPassword.ps1 ({Operator}); random one-time password written to {file}; " +
            "must change at the next sign-in",
            audit.Details);
        AssertNoSecret(db, password);
        Assert.DoesNotContain(password, outcome.Message, StringComparison.Ordinal);

        // The pre-SEC-1 file got the same additive schema changes as a first start; nothing was lost.
        Assert.Equal(1L, fx.Scalar("SELECT COUNT(*) FROM pragma_table_info('Cameras') WHERE name = 'SourceCredential';"));
        Assert.Equal(1L, fx.Scalar("SELECT COUNT(*) FROM Cameras WHERE Name = 'Gate [Test: disabled]';"));
        Assert.Equal(1L, fx.Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND name = 'AuditLogs_NoUpdate';"));
    }

    [Fact]
    public void Reset_RefusesAnotherRole_AndAnUnknownName_WithoutAnyChange()
    {
        using var fx = new PreSec1Database(("admin", "Admin", true), ("chief", "Admin", true), ("op1", "Operator", true));
        using var db = fx.Open();
        string operatorFile = fx.NewFilePath(), unknownFile = fx.NewFilePath();

        var asOperator = AdminPasswordReset.Reset(db, "op1", operatorFile, Operator, Now);
        var unknown = AdminPasswordReset.Reset(db, "ghost", unknownFile, Operator, Now);

        Assert.Equal(AdminPasswordReset.Refused, asOperator.ExitCode);
        Assert.Equal("Refusing: account 'op1' has the role Operator, not Admin; this tool never changes a role.", asOperator.Message);
        Assert.Equal(AdminPasswordReset.Refused, unknown.ExitCode);
        Assert.Equal("Refusing: no account 'ghost'. Active Admin accounts: admin, chief.", unknown.Message);
        Assert.False(File.Exists(operatorFile));
        Assert.False(File.Exists(unknownFile));
        Assert.Null(db.GetUserByUsername("ghost"));
        AssertUnchanged(fx, db, "admin", "chief", "op1");
        Assert.DoesNotContain(db.GetRecentAuditEntries(100), e => e.Action == AuditActions.AdminPasswordReset);
    }

    [Fact]
    public void Reset_WithNoActiveAdmin_CreatesAdmin_AndOnlyUnderThatName()
    {
        using var fx = new PreSec1Database(("op1", "Operator", true));
        using var db = fx.Open();
        string bobFile = fx.NewFilePath(), adminFile = fx.NewFilePath();

        var bob = AdminPasswordReset.Reset(db, "bob", bobFile, Operator, Now);
        Assert.Equal(AdminPasswordReset.Refused, bob.ExitCode);
        Assert.Equal("Refusing: no account 'bob' and no active Admin: reset 'admin' to create it.", bob.Message);
        Assert.False(File.Exists(bobFile));

        var created = AdminPasswordReset.Reset(db, "admin", adminFile, Operator, Now);

        Assert.True(created.ExitCode == AdminPasswordReset.Succeeded, created.Message);
        Assert.StartsWith("Admin 'admin' (Id 2): account created (no active Admin existed). One-time password written to ", created.Message);
        var admin = db.GetUserByUsername("admin")!;
        Assert.Equal(AccessControl.Admin, admin.Role);
        Assert.Equal("System Administrator", admin.DisplayName);
        Assert.True(admin.IsActive);
        Assert.True(admin.MustChangePassword);
        Assert.Equal(Now, admin.CreatedUtc.ToUniversalTime());
        Assert.True(Verifies(admin, ReadPassword(adminFile, "admin")));
        var audit = Assert.Single(db.GetRecentAuditEntries(100), e => e.Action == AuditActions.AdminPasswordReset);
        Assert.StartsWith("account created (no active Admin existed) by Reset-AdminPassword.ps1", audit.Details);
        AssertUnchanged(fx, db, "op1");
    }

    [Fact]
    public void Reset_ADeactivatedAdmin_IsReactivatedOnlyWhenNoActiveAdminExists()
    {
        using (var fx = new PreSec1Database(("old", "Admin", false), ("chief", "Admin", true)))
        using (var db = fx.Open())
        {
            string file = fx.NewFilePath();
            var refused = AdminPasswordReset.Reset(db, "old", file, Operator, Now);

            Assert.Equal(AdminPasswordReset.Refused, refused.ExitCode);
            Assert.Equal("Refusing: account 'old' is deactivated. Another Admin can reactivate it on /users " +
                         "(active Admin accounts: chief).", refused.Message);
            Assert.False(File.Exists(file));
            Assert.False(db.GetUserByUsername("old")!.IsActive);
            AssertUnchanged(fx, db, "old", "chief");
        }

        using (var fx = new PreSec1Database(("old", "Admin", false), ("op1", "Operator", true)))
        using (var db = fx.Open())
        {
            string file = fx.NewFilePath();
            var reactivated = AdminPasswordReset.Reset(db, "old", file, Operator, Now);

            Assert.True(reactivated.ExitCode == AdminPasswordReset.Succeeded, reactivated.Message);
            Assert.StartsWith("Admin 'old' (Id 1): password reset; account reactivated (no active Admin existed).", reactivated.Message);
            var old = db.GetUserByUsername("old")!;
            Assert.True(old.IsActive);
            Assert.True(old.MustChangePassword);
            Assert.True(Verifies(old, ReadPassword(file, "old")));
            AssertUnchanged(fx, db, "op1");
        }
    }

    [Fact]
    public void Reset_NeverOverwritesAnExistingFile()
    {
        using var fx = new PreSec1Database(("admin", "Admin", true));
        using var db = fx.Open();
        string file = fx.NewFilePath();
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "an earlier reset");

        var outcome = AdminPasswordReset.Reset(db, "admin", file, Operator, Now);

        Assert.Equal(AdminPasswordReset.Refused, outcome.ExitCode);
        Assert.Equal($"Refusing: {file} already exists; a one-time password file is never overwritten.", outcome.Message);
        Assert.Equal("an earlier reset", File.ReadAllText(file));
        AssertUnchanged(fx, db, "admin");
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void Reset_TheFile_IsReadableOnlyByThisWindowsAccountAndSystem()
    {
        using var fx = new PreSec1Database(("admin", "Admin", true));
        using var db = fx.Open();
        string file = fx.NewFilePath();

        Assert.Equal(AdminPasswordReset.Succeeded, AdminPasswordReset.Reset(db, "admin", file, Operator, Now).ExitCode);

        string self = WindowsIdentity.GetCurrent().User!.Value;
        string system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Value;
        foreach (FileSystemSecurity security in new FileSystemSecurity[]
                 {
                     new FileInfo(file).GetAccessControl(),
                     new DirectoryInfo(Path.GetDirectoryName(file)!).GetAccessControl()
                 })
        {
            Assert.True(security.AreAccessRulesProtected);
            var sids = security.GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .Select(r => r.IdentityReference.Value)
                .Distinct()
                .OrderBy(s => s, StringComparer.Ordinal);
            Assert.Equal(new[] { self, system }.OrderBy(s => s, StringComparer.Ordinal), sids);
        }
    }

    // ---- The command line (Program.cs entry) --------------------------------

    [Fact]
    public void CommandLine_Refusals_ChangeAndCreateNothing()
    {
        using var fx = new PreSec1Database(("admin", "Admin", true));
        string file = fx.NewFilePath();
        string missing = Path.Combine(fx.Root, "elsewhere", "facerec.db");
        var sqlite = new Dictionary<string, string?> { ["RecognitionSettings:DatabasePath"] = fx.DatabasePath };

        var usage = RunCommandLine(sqlite, "--reset-admin");
        var relative = RunCommandLine(sqlite, "--reset-admin", "admin", "--reset-admin-file", "reset.txt");
        var mock = RunCommandLine(new Dictionary<string, string?> { ["UseMockDatabase"] = "true" },
            "--reset-admin", "admin", "--reset-admin-file", file);
        var noDatabase = RunCommandLine(new Dictionary<string, string?> { ["RecognitionSettings:DatabasePath"] = missing },
            "--reset-admin=admin", "--reset-admin-file=" + file);

        foreach (var (exitCode, output) in new[] { usage, relative, mock, noDatabase })
        {
            Assert.Equal(AdminPasswordReset.Refused, exitCode);
            Assert.StartsWith("Refusing: ", output);
        }
        Assert.Contains("usage: --reset-admin <username> --reset-admin-file <absolute path", usage.Output);
        Assert.Contains("--reset-admin-file must be an absolute path.", relative.Output);
        Assert.Contains("UseMockDatabase is true: there is no stored account to reset.", mock.Output);
        Assert.Contains($"database file not found: {missing} (refusing to create a new one).", noDatabase.Output);
        Assert.False(Directory.Exists(Path.GetDirectoryName(missing)), "A missing database must never be created.");
        Assert.False(File.Exists(file));
        using var db = fx.Open();
        AssertUnchanged(fx, db, "admin");
    }

    [Fact]
    public void CommandLine_Success_PrintsOneLineWithoutThePassword()
    {
        using var fx = new PreSec1Database(("admin", "Admin", true));
        string file = fx.NewFilePath();

        var run = RunCommandLine(new Dictionary<string, string?> { ["RecognitionSettings:DatabasePath"] = fx.DatabasePath },
            "--reset-admin", "admin", "--reset-admin-file", file);

        Assert.True(run.ExitCode == AdminPasswordReset.Succeeded, run.Output);
        string password = ReadPassword(file, "admin");
        Assert.Single(run.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        Assert.StartsWith("Admin 'admin' (Id 1): password reset. One-time password written to " + file, run.Output);
        Assert.DoesNotContain(password, run.Output, StringComparison.Ordinal);
        using var db = fx.Open();
        Assert.True(Verifies(db.GetUserByUsername("admin")!, password));
    }

    // ---- The real executable -----------------------------------------------

    [Fact]
    public void WebExecutable_ResetsWithoutStartingTheHost_NeedsNoKeyRing_AndNeverPrintsOrLogsThePassword()
    {
        using var fx = new PreSec1Database(("admin", "Admin", true));
        string exe = Ops2ExitCodeTests.AppExecutable("CampusGuard.Web");
        // As Reset-AdminPassword.ps1 runs it: Production, the release folder as the
        // content root, no key ring, no hub key, no URL.
        string[] Arguments(string user, string file) => new[]
        {
            "--reset-admin", user, "--reset-admin-file", file,
            "--contentRoot", Path.GetDirectoryName(exe)!, "--environment", "Production",
            $"--RecognitionSettings:DatabasePath={fx.DatabasePath}", $"--Dashboard:DatabasePath={fx.DatabasePath}",
            "--UseMockDatabase=false", "--UsePostgres=false"
        };

        string refusedFile = fx.NewFilePath();
        var refused = Ops2ExitCodeTests.RunApp(exe, Arguments("ghost", refusedFile));
        string file = fx.NewFilePath();
        var run = Ops2ExitCodeTests.RunApp(exe, Arguments("admin", file));

        Assert.True(refused.ExitCode == AdminPasswordReset.Refused, $"exit code {refused.ExitCode}\n{refused.Output}");
        Assert.Contains("Refusing: no account 'ghost'. Active Admin accounts: admin.", refused.StdOut);
        Assert.False(File.Exists(refusedFile));

        Assert.True(run.ExitCode == AdminPasswordReset.Succeeded, $"exit code {run.ExitCode}\n{run.Output}");
        string password = ReadPassword(file, "admin");
        Assert.Contains("Admin 'admin' (Id 1): password reset. One-time password written to " + file, run.StdOut);
        Assert.Equal("", run.StdErr.Trim());
        Assert.DoesNotContain("Now listening", run.Output);
        Assert.DoesNotContain(password, run.Output, StringComparison.Ordinal);

        string log = Ops2ExitCodeTests.ReadLogs(fx.Root);
        Assert.Contains("Administrator password reset not done: Refusing: no account 'ghost'", log);
        Assert.Contains("Admin 'admin' (Id 1): password reset.", log);
        Assert.DoesNotContain(password, log, StringComparison.Ordinal);

        using var db = fx.Open();
        var admin = db.GetUserByUsername("admin")!;
        Assert.True(Verifies(admin, password));
        Assert.True(admin.MustChangePassword);
        Assert.Contains(db.GetRecentAuditEntries(100), e => e.Action == AuditActions.AdminPasswordReset && e.Target == "admin");
        AssertNoSecret(db, password);
    }

    // ---- Helpers -------------------------------------------------------------

    private static (int ExitCode, string Output) RunCommandLine(Dictionary<string, string?> settings, params string[] args)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        using var output = new StringWriter();
        int exitCode = AdminPasswordReset.RunFromCommandLine(configuration, args, NullLoggerFactory.Instance, output);
        return (exitCode, output.ToString());
    }

    private static string ReadPassword(string file, string username)
    {
        Assert.True(File.Exists(file), $"{file} was not written.");
        string[] lines = File.ReadAllLines(file);
        Assert.Equal("CampusGuard administrator password reset (one-time)", lines[0]);
        Assert.Contains("Username: " + username, lines);
        string line = Assert.Single(lines, l => l.StartsWith("Password: ", StringComparison.Ordinal));
        return line["Password: ".Length..];
    }

    private static bool Verifies(User user, string password) =>
        new PasswordHasher<User>().VerifyHashedPassword(user, user.PasswordHash, password) != PasswordVerificationResult.Failed;

    private static void AssertUnchanged(PreSec1Database fx, SqliteFaceDatabase db, params string[] usernames)
    {
        foreach (string username in usernames)
        {
            var user = db.GetUserByUsername(username)!;
            Assert.Equal(fx.Hashes[username], user.PasswordHash);
            Assert.False(user.MustChangePassword);
        }
    }

    private static void AssertNoSecret(SqliteFaceDatabase db, string secret)
    {
        foreach (var entry in db.GetRecentAuditEntries(500))
        {
            Assert.DoesNotContain(secret, entry.Username ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, entry.Target ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, entry.Details ?? string.Empty, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A database as release 17b0ae9 (before SEC-1) left it: Users, AuditLogs and
    /// Cameras in their old form (no SourceCredential, no append-only triggers),
    /// accounts hashed here with passwords that stay in memory.
    /// </summary>
    private sealed class PreSec1Database : IDisposable
    {
        private const string Schema = """
            CREATE TABLE Users (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Username TEXT NOT NULL UNIQUE,
                PasswordHash TEXT NOT NULL,
                DisplayName TEXT NOT NULL,
                Role TEXT NOT NULL,
                IsActive INTEGER NOT NULL,
                MustChangePassword INTEGER NOT NULL,
                CreatedUtc TEXT NOT NULL,
                LastLoginUtc TEXT NULL);
            CREATE TABLE AuditLogs (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                TimestampUtc TEXT NOT NULL,
                Username TEXT NOT NULL,
                Action TEXT NOT NULL,
                Target TEXT NOT NULL DEFAULT '',
                Details TEXT NOT NULL DEFAULT '');
            CREATE TABLE Cameras (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Name TEXT NOT NULL,
                Source TEXT NOT NULL,
                Enabled INTEGER NOT NULL,
                ShowPreview INTEGER NOT NULL,
                Direction TEXT NOT NULL,
                Purpose TEXT NOT NULL,
                OperationalPurpose TEXT NOT NULL DEFAULT 'Observation',
                IsEntryExitSource INTEGER NOT NULL DEFAULT 0,
                AssociatedAccessPointId TEXT NOT NULL DEFAULT '',
                DoorControllerId TEXT NOT NULL DEFAULT '',
                RestrictedAreaId INTEGER NULL);
            INSERT INTO Cameras (Name, Source, Enabled, ShowPreview, Direction, Purpose)
                VALUES ('Gate [Test: disabled]', 'verify-no-camera', 0, 0, 'Entry', 'Face');
            """;

        public PreSec1Database(params (string Username, string Role, bool Active)[] users)
        {
            Root = TestTempRoot.NewDirectory("ops2-reset");
            DatabasePath = Path.Combine(Root, "Data", "facerec.db");
            Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);

            using var connection = new SqliteConnection($"Data Source={DatabasePath};Pooling=False");
            connection.Open();
            using (var schema = connection.CreateCommand())
            {
                schema.CommandText = Schema;
                schema.ExecuteNonQuery();
            }
            var hasher = new PasswordHasher<User>();
            foreach (var (username, role, active) in users)
            {
                string password = PasswordPolicy.GenerateTemporary(16);
                string hash = hasher.HashPassword(new User { Username = username }, password);
                Passwords[username] = password;
                Hashes[username] = hash;
                using var insert = connection.CreateCommand();
                insert.CommandText =
                    "INSERT INTO Users (Username, PasswordHash, DisplayName, Role, IsActive, MustChangePassword, CreatedUtc, LastLoginUtc) " +
                    "VALUES ($username, $hash, $display, $role, $active, 0, $created, NULL);";
                insert.Parameters.AddWithValue("$username", username);
                insert.Parameters.AddWithValue("$hash", hash);
                insert.Parameters.AddWithValue("$display", username);
                insert.Parameters.AddWithValue("$role", role);
                insert.Parameters.AddWithValue("$active", active ? 1 : 0);
                insert.Parameters.AddWithValue("$created", Now.AddDays(-30).ToString("o"));
                insert.ExecuteNonQuery();
            }
        }

        public string Root { get; }

        public string DatabasePath { get; }

        public Dictionary<string, string> Passwords { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, string> Hashes { get; } = new(StringComparer.Ordinal);

        public string NewFilePath() =>
            Path.Combine(Root, "admin-reset", $"admin-reset-{Guid.NewGuid():N}.txt");

        public SqliteFaceDatabase Open()
        {
            var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, DatabasePath);
            Assert.True(db.IsAvailable, "The pre-SEC-1 test database did not open.");
            return db;
        }

        public long Scalar(string sql)
        {
            using var connection = new SqliteConnection($"Data Source={DatabasePath};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return (long)command.ExecuteScalar()!;
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            TestTempRoot.TryDelete(Root);
        }
    }
}
