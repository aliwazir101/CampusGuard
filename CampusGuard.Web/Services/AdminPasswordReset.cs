using System.Globalization;
using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure;
using CampusGuard.Infrastructure.Common;
using CampusGuard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;

namespace CampusGuard.Web.Services;

/// <summary>
/// OPS-2b2: offline administrator password reset. deploy\Reset-AdminPassword.ps1
/// runs <c>CampusGuard.Web.exe --reset-admin &lt;username&gt; --reset-admin-file
/// &lt;path&gt;</c> while the dashboard and the Worker are stopped; the web host
/// never starts and no key ring is needed.
/// <list type="bullet">
/// <item>An existing Admin account gets a random one-time password and must change
/// it at the next sign-in. A deactivated Admin is reactivated only when no active
/// Admin exists (otherwise another Admin decides, on /users).</item>
/// <item>With no active Admin and no account of that name, <c>admin</c> is
/// created. Other roles are refused: the tool never changes a role.</item>
/// <item>The password goes only into the new file (protected ACL: the Windows
/// account running the tool and SYSTEM), never to the console, a log or the
/// audit row. An existing file is never overwritten.</item>
/// <item>The sign-in lockout lives only in a running Web's memory, so there is
/// none to clear here; the new hash changes the password stamp, which ends every
/// session of the account.</item>
/// <item>The database is opened as the Web opens it, so a pre-SEC-1 database gets
/// the same additive schema changes as at a first start. The camera credential
/// migration does not run here.</item>
/// </list>
/// </summary>
public static class AdminPasswordReset
{
    public const string Argument = "--reset-admin";
    public const string FileArgument = "--reset-admin-file";
    public const int Succeeded = 0;
    public const int Failed = 1;
    public const int Refused = 2;
    public const int PasswordLength = 20;

    private const string UsernamePrefix = "Username: ";

    public sealed record Outcome(int ExitCode, string Message);

    public static bool IsRequested(IReadOnlyList<string> args) =>
        args.Any(a => a.Equals(Argument, StringComparison.OrdinalIgnoreCase) ||
                      a.StartsWith(Argument + "=", StringComparison.OrdinalIgnoreCase));

    /// <summary>Program.cs entry: parses the arguments, opens the database, resets, prints one line.</summary>
    public static int RunFromCommandLine(IConfiguration configuration, IReadOnlyList<string> args,
        ILoggerFactory loggers, TextWriter output)
    {
        var logger = loggers.CreateLogger("CampusGuard.AdminPasswordReset");
        Outcome outcome = Run(configuration, args, loggers);
        output.WriteLine(outcome.Message);
        if (outcome.ExitCode == Succeeded)
            logger.LogWarning("{Message}", outcome.Message);
        else
            logger.LogError("Administrator password reset not done: {Message}", outcome.Message);
        return outcome.ExitCode;
    }

    private static Outcome Run(IConfiguration configuration, IReadOnlyList<string> args, ILoggerFactory loggers)
    {
        if (!TryReadValue(args, Argument, out string? username) || !TryReadValue(args, FileArgument, out string? file) ||
            string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(file))
        {
            return Refuse($"usage: {Argument} <username> {FileArgument} <absolute path of the new one-time password file>.");
        }
        if (!Path.IsPathFullyQualified(file))
            return Refuse($"{FileArgument} must be an absolute path.");

        var choice = DependencyInjection.ChooseFaceDatabase(configuration);
        IFaceDatabase database;
        switch (choice.Kind)
        {
            case FaceDatabaseKind.Mock:
                return Refuse("UseMockDatabase is true: there is no stored account to reset.");
            case FaceDatabaseKind.PostgreSql:
                database = new PostgreSqlFaceDatabase(
                    loggers.CreateLogger<PostgreSqlFaceDatabase>(), choice.PostgresConnectionString);
                break;
            default:
                string path = PortablePath.Resolve(choice.SqlitePath);
                if (!Path.IsPathRooted(path))
                    path = Path.Combine(AppContext.BaseDirectory, path);
                // Never create a database: a path typo must not produce an empty one with a new admin.
                if (!File.Exists(path))
                    return Refuse($"database file not found: {Path.GetFullPath(path)} (refusing to create a new one).");
                database = new SqliteFaceDatabase(loggers.CreateLogger<SqliteFaceDatabase>(), path);
                break;
        }

        try
        {
            if (!database.IsAvailable)
                return Fail("the database could not be opened (see web-<date>.log); nothing was changed.");
            return Reset(database, username.Trim(), Path.GetFullPath(file),
                $@"{Environment.UserDomainName}\{Environment.UserName} on {Environment.MachineName}", DateTime.UtcNow);
        }
        finally
        {
            (database as IDisposable)?.Dispose();
        }
    }

    /// <summary>The reset itself, on an open database (tests call it directly).</summary>
    public static Outcome Reset(IFaceDatabase database, string username, string passwordFile, string operatorName, DateTime nowUtc)
    {
        if (File.Exists(passwordFile))
            return Refuse($"{passwordFile} already exists; a one-time password file is never overwritten.");

        var activeAdmins = database.GetUsers().Where(u => u.IsActive && IsAdmin(u)).Select(u => u.Username).ToList();
        string activeList = activeAdmins.Count > 0 ? string.Join(", ", activeAdmins) : "none";
        var user = database.GetUserByUsername(username);
        string change;

        if (user is null)
        {
            if (activeAdmins.Count > 0)
                return Refuse($"no account '{username}'. Active Admin accounts: {activeList}.");
            if (!string.Equals(username, InitialAdminAccount.Username, StringComparison.Ordinal))
                return Refuse($"no account '{username}' and no active Admin: reset '{InitialAdminAccount.Username}' to create it.");
            user = new User
            {
                Username = InitialAdminAccount.Username,
                DisplayName = "System Administrator",
                Role = AccessControl.Admin,
                IsActive = true,
                CreatedUtc = nowUtc
            };
            change = "account created (no active Admin existed)";
        }
        else if (!IsAdmin(user))
        {
            return Refuse($"account '{user.Username}' has the role {user.Role}, not Admin; this tool never changes a role.");
        }
        else if (!user.IsActive)
        {
            if (activeAdmins.Count > 0)
                return Refuse($"account '{user.Username}' is deactivated. Another Admin can reactivate it on /users " +
                              $"(active Admin accounts: {activeList}).");
            user.IsActive = true;
            change = "password reset; account reactivated (no active Admin existed)";
        }
        else
        {
            change = "password reset";
        }

        string password = PasswordPolicy.GenerateTemporary(PasswordLength);
        user.PasswordHash = new PasswordHasher<User>().HashPassword(user, password);
        user.MustChangePassword = true;

        // The file first: a reset nobody can read is worse than none.
        string? folder = Path.GetDirectoryName(passwordFile);
        if (folder is null)
            return Refuse($"{FileArgument} names no folder.");
        try
        {
            string text =
                "CampusGuard administrator password reset (one-time)" + Environment.NewLine +
                "Created (UTC): " + nowUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + Environment.NewLine +
                UsernamePrefix + user.Username + Environment.NewLine +
                "Password: " + password + Environment.NewLine +
                Environment.NewLine +
                "Sign in to the dashboard with these details. A new password (12 to 128 characters)" + Environment.NewLine +
                "is required at once. Delete this file after that change." + Environment.NewLine;
            if (OperatingSystem.IsWindows())
                InitialAdminPasswordFile.WriteRestrictedWindows(folder, passwordFile, text);
            else
                InitialAdminPasswordFile.WriteRestrictedUnix(folder, passwordFile, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return Fail($"the one-time password file could not be written ({ex.GetType().Name}: {ex.Message}); nothing was changed.");
        }

        int id;
        try
        {
            id = database.SaveUser(user);
        }
        catch (Exception ex)
        {
            TryDelete(passwordFile);
            return Fail($"the account could not be saved ({ex.GetType().Name}); the file was removed and nothing was changed.");
        }
        if (id <= 0)
        {
            TryDelete(passwordFile);
            return Fail("the account could not be saved; the file was removed and nothing was changed.");
        }

        database.SaveAuditEntry(new AuditEntry
        {
            TimestampUtc = nowUtc,
            Username = "system",
            Action = AuditActions.AdminPasswordReset,
            Target = user.Username,
            Details = $"{change} by Reset-AdminPassword.ps1 ({operatorName}); random one-time password written to " +
                      $"{passwordFile}; must change at the next sign-in"
        });

        return new Outcome(Succeeded,
            $"Admin '{user.Username}' (Id {id}): {change}. One-time password written to {passwordFile} " +
            "(readable only by this Windows account and SYSTEM). It must be changed at the next sign-in; " +
            "the account's existing sessions end at their next request.");
    }

    private static bool IsAdmin(User user) =>
        string.Equals(user.Role, AccessControl.Admin, StringComparison.OrdinalIgnoreCase);

    private static Outcome Refuse(string message) => new(Refused, "Refusing: " + message);

    private static Outcome Fail(string message) => new(Failed, "Failed: " + message);

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary><c>--name value</c> or <c>--name=value</c>; false when the value is missing or another option.</summary>
    private static bool TryReadValue(IReadOnlyList<string> args, string name, out string? value)
    {
        value = null;
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
            {
                value = args[i][(name.Length + 1)..];
                return value.Length > 0;
            }
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    return false;
                value = args[i + 1];
                return true;
            }
        }
        return false;
    }
}
