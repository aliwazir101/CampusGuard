using System.Globalization;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Infrastructure.Common;
using CampusGuard.Web.Configuration;
using Microsoft.AspNetCore.Identity;

namespace CampusGuard.Web.Services;

/// <summary>Outcome of a sign-in attempt: the account, or the public error message.</summary>
public sealed record SignInAttempt(User? User, string? Error)
{
    public bool Succeeded => User != null;
}

/// <summary>
/// The credential check behind POST /login-endpoint. The rules of the login
/// hardening stay as they were: per-account lockout first, a dummy hash for
/// unknown names, the hash verified before the IsActive gate, and the SAME
/// public message for every failure. SEC-1 adds: a password that needs
/// rehashing is accepted (and rehashed), and a password that fails the
/// policy sets MustChangePassword (D17, addition 4).
/// </summary>
public sealed class AccountSignIn
{
    // UI-PLAN P0 (owner decision D17): plain words, still the one message for every refusal.
    public const string InvalidCredentials = "The username or password is not right.";

    private readonly IFaceDatabase _database;
    private readonly LoginThrottleService _throttle;
    private readonly ILogger<AccountSignIn> _logger;
    private readonly PasswordHasher<User> _hasher = new();

    public AccountSignIn(IFaceDatabase database, LoginThrottleService throttle, ILogger<AccountSignIn> logger)
    {
        _database = database;
        _throttle = throttle;
        _logger = logger;
    }

    public SignInAttempt Verify(string username, string password)
    {
        if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
            return new(null, "Please enter username and password");

        // Per-ACCOUNT lockout (sliding window), checked before any database
        // or hashing work so locked attempts stay cheap.
        if (_throttle.IsLockedOut(username, out int retryMinutes))
        {
            // A name that matches no account may be a password typed into the
            // wrong box: it is never logged or audited as typed (SEC-1 D19).
            string blockedName = AuditText.LoginName(username, _database.GetUserByUsername(username) != null);
            _logger.LogWarning(
                "Login blocked for {Username}: account throttled ({RetryMinutes} min remaining).",
                blockedName, retryMinutes);
            _database.SaveAuditEntry(new AuditEntry
                { Username = blockedName, Action = "LoginBlocked", Details = "account throttled" });
            return new(null, $"Too many failed attempts. Try again in {retryMinutes} minute(s).");
        }

        var user = _database.GetUserByUsername(username);
        if (user == null)
        {
            // Burn one verification against a throwaway hash so an unknown
            // username costs the same time as a wrong password - response
            // timing must not enumerate valid accounts.
            _hasher.VerifyHashedPassword(new User(), LoginSecurity.DummyPasswordHash, password);
            _throttle.RecordFailure(username);
            string unknownName = AuditText.LoginName(username, accountExists: false);
            _logger.LogWarning("Login failed for {Username}: unknown username.", unknownName);
            _database.SaveAuditEntry(new AuditEntry
                { Username = unknownName, Action = "LoginFailed", Details = "unknown username" });
            return new(null, InvalidCredentials);
        }

        // The hash is verified BEFORE the IsActive gate so that inactive
        // accounts and wrong passwords cost the same time and return the
        // SAME public message - the login form must not reveal that an
        // account exists but is disabled. The audit trail keeps the true
        // reason for administrators.
        var verifyResult = _hasher.VerifyHashedPassword(user, user.PasswordHash, password);

        if (!user.IsActive)
        {
            _throttle.RecordFailure(username);
            _logger.LogWarning("Login failed for {Username}: account inactive.", username);
            _database.SaveAuditEntry(new AuditEntry
                { Username = username, Action = "LoginFailed", Details = "account inactive" });
            return new(null, InvalidCredentials);
        }

        if (verifyResult == PasswordVerificationResult.Failed)
        {
            _throttle.RecordFailure(username);
            _logger.LogWarning("Login failed for {Username}: wrong password.", username);
            _database.SaveAuditEntry(new AuditEntry
                { Username = username, Action = "LoginFailed", Details = "wrong password" });
            return new(null, InvalidCredentials);
        }

        _throttle.RecordSuccess(username);

        // An older hash format or iteration count: store the current one.
        if (verifyResult == PasswordVerificationResult.SuccessRehashNeeded)
            user.PasswordHash = _hasher.HashPassword(user, password);

        // SEC-1 addition 4: the password just proven fails the policy (too
        // short, the username, or the old default) -> change it before
        // anything else. The reason is not recorded: it would describe the
        // password.
        bool policyChange = !user.MustChangePassword && PasswordPolicy.RequiresChange(password, user.Username);
        if (policyChange)
            user.MustChangePassword = true;

        _logger.LogInformation("Login succeeded for {Username}.", username);
        user.LastLoginUtc = DateTime.UtcNow;
        _database.SaveUser(user);
        _database.SaveAuditEntry(new AuditEntry
            { Username = username, Action = "LoginSucceeded" });
        if (policyChange)
        {
            _database.SaveAuditEntry(new AuditEntry
            {
                Username = username,
                Action = AuditActions.PasswordChangeRequired,
                Target = username,
                Details = "password does not meet the policy; change required before any other page"
            });
        }

        return new(user, null);
    }
}

/// <summary>Outcome of a password change: null error = changed.</summary>
public sealed record PasswordChangeOutcome(string? Error)
{
    public bool Succeeded => Error == null;
}

/// <summary>
/// The signed-in user changes their own password. Server-side policy (D17),
/// rehash-tolerant verification, audit, the end of the account's other
/// sessions (new password stamp) and removal of the one-time initial-admin
/// password file (D18).
/// </summary>
public sealed class AccountPasswordChange
{
    private readonly IFaceDatabase _database;
    private readonly UserSecurityEvents _events;
    private readonly InitialAdminPasswordFile _initialAdminFile;
    private readonly ILogger<AccountPasswordChange> _logger;
    private readonly PasswordHasher<User> _hasher = new();

    public AccountPasswordChange(
        IFaceDatabase database,
        UserSecurityEvents events,
        InitialAdminPasswordFile initialAdminFile,
        ILogger<AccountPasswordChange> logger)
    {
        _database = database;
        _events = events;
        _initialAdminFile = initialAdminFile;
        _logger = logger;
    }

    public PasswordChangeOutcome Change(string? username, string currentPassword, string newPassword, string confirmPassword)
    {
        if (string.IsNullOrEmpty(currentPassword) || string.IsNullOrEmpty(newPassword) || string.IsNullOrEmpty(confirmPassword))
            return new("Please fill in all fields.");

        if (newPassword != confirmPassword)
            return new("New passwords do not match.");

        if (string.IsNullOrEmpty(username))
            return new("Session invalid. Please refresh the page.");

        string? policyError = PasswordPolicy.Validate(newPassword, username);
        if (policyError != null)
            return new(policyError);

        var user = _database.GetUserByUsername(username);
        if (user == null || !user.IsActive)
            return new("User not found in system database.");

        if (_hasher.VerifyHashedPassword(user, user.PasswordHash, currentPassword) == PasswordVerificationResult.Failed)
        {
            _database.SaveAuditEntry(new AuditEntry
            {
                Username = username,
                Action = AuditActions.PasswordChangeFailed,
                Target = username,
                Details = "current password incorrect"
            });
            return new("Current password is incorrect.");
        }

        if (string.Equals(newPassword, currentPassword, StringComparison.Ordinal))
            return new("The new password must be different from the current one.");

        user.PasswordHash = _hasher.HashPassword(user, newPassword);
        user.MustChangePassword = false;
        if (_database.SaveUser(user) <= 0)
            return new("The new password could not be saved. Try again.");

        _database.SaveAuditEntry(new AuditEntry
            { Username = username, Action = AuditActions.PasswordChanged, Target = username });

        // Every session of this account (this one included) carries the old
        // password stamp: the next request re-checks and ends it.
        _events.Touch(username);

        if (_initialAdminFile.RemoveFor(user.Username))
        {
            _logger.LogInformation("One-time initial-admin password file removed after the first password change.");
            _database.SaveAuditEntry(new AuditEntry
            {
                Username = username,
                Action = AuditActions.InitialAdminPasswordFileRemoved,
                Target = username,
                Details = "removed after the first password change"
            });
        }

        return new((string?)null);
    }
}

/// <summary>
/// SEC-1 D18: the one-time password of the first administrator lives in a
/// file readable only by the account that runs the dashboard (and SYSTEM),
/// never in code, config or logs. Written only when the Users table is empty;
/// removed by <see cref="AccountPasswordChange"/> after the first change.
/// </summary>
public sealed class InitialAdminPasswordFile
{
    public const string FileName = "initial-admin-password.txt";
    public const string FolderSetting = AuthSecuritySettings.SectionName + ":InitialAdminPasswordFolder";

    private const string UsernamePrefix = "Username: ";

    public InitialAdminPasswordFile(string? folder) => Folder = folder;

    /// <summary>The folder, or null when none is configured (Production without the setting).</summary>
    public string? Folder { get; }

    public string? FilePath => Folder == null ? null : Path.Combine(Folder, FileName);

    /// <summary>
    /// <c>AuthSecurity:InitialAdminPasswordFolder</c> when set. Otherwise a
    /// Secrets folder beside the data folder in Development (like the key
    /// ring), and none in Production (the shipped config sets it under
    /// D:\CampusGuardRuntime\secrets).
    /// </summary>
    public static string? ResolveFolder(IConfiguration configuration, bool isProduction)
    {
        string? configured = configuration[FolderSetting];
        if (!string.IsNullOrWhiteSpace(configured))
        {
            string path = PortablePath.Resolve(configured);
            if (!Path.IsPathRooted(path))
                path = Path.Combine(AppContext.BaseDirectory, path);
            return Path.GetFullPath(path);
        }

        if (isProduction)
            return null;

        string database = PortablePath.Resolve(configuration["RecognitionSettings:DatabasePath"] ?? "Data/facerec.db");
        if (!Path.IsPathRooted(database))
            database = Path.Combine(AppContext.BaseDirectory, database);
        string? dataDirectory = Path.GetDirectoryName(Path.GetFullPath(database));
        string root = (dataDirectory is null ? null : Directory.GetParent(dataDirectory)?.FullName)
                      ?? AppContext.BaseDirectory;
        return Path.Combine(root, "Secrets");
    }

    /// <summary>Writes the file (replacing a stale one); false with a reason when it cannot.</summary>
    public bool TryWrite(string username, string password, DateTime createdUtc, out string? error)
    {
        error = null;
        if (Folder == null || FilePath == null)
        {
            error = "no folder configured";
            return false;
        }

        string text =
            "CampusGuard initial administrator (one-time)" + Environment.NewLine +
            "Created (UTC): " + createdUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + Environment.NewLine +
            UsernamePrefix + username + Environment.NewLine +
            "Password: " + password + Environment.NewLine +
            Environment.NewLine +
            "Sign in to the dashboard with these details. A new password (12 to 128 characters)" + Environment.NewLine +
            "is required at once; this file is deleted automatically after that change." + Environment.NewLine;

        try
        {
            if (File.Exists(FilePath))
                File.Delete(FilePath);

            if (OperatingSystem.IsWindows())
                WriteRestrictedWindows(Folder, FilePath, text);
            else
                WriteRestrictedUnix(Folder, FilePath, text);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            error = ex.GetType().Name + ": " + ex.Message;
            return false;
        }
    }

    /// <summary>Deletes the file when it belongs to <paramref name="username"/>; true when it did.</summary>
    public bool RemoveFor(string username)
    {
        try
        {
            if (FilePath == null || !File.Exists(FilePath))
                return false;

            string? owner = File.ReadLines(FilePath)
                .FirstOrDefault(line => line.StartsWith(UsernamePrefix, StringComparison.Ordinal))?
                [UsernamePrefix.Length..].Trim();
            if (!string.Equals(owner, username, StringComparison.OrdinalIgnoreCase))
                return false;

            File.Delete(FilePath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    internal static void WriteRestrictedWindows(string folder, string path, string text)
    {
        var self = WindowsIdentity.GetCurrent().User
                   ?? throw new UnauthorizedAccessException("The current Windows account has no SID.");
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);

        if (!Directory.Exists(folder))
        {
            var directorySecurity = new DirectorySecurity();
            directorySecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            foreach (var sid in new[] { self, system })
            {
                directorySecurity.AddAccessRule(new FileSystemAccessRule(
                    sid, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None, AccessControlType.Allow));
            }

            new DirectoryInfo(folder).Create(directorySecurity);
        }

        // The file carries its own protected ACL, whatever the folder allows.
        var fileSecurity = new FileSecurity();
        fileSecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in new[] { self, system })
            fileSecurity.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));

        using var stream = new FileInfo(path).Create(
            FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, 4096, FileOptions.None, fileSecurity);
        using var writer = new StreamWriter(stream);
        writer.Write(text);
    }

    [UnsupportedOSPlatform("windows")]
    internal static void WriteRestrictedUnix(string folder, string path, string text)
    {
        Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var stream = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        });
        using var writer = new StreamWriter(stream);
        writer.Write(text);
    }
}

public enum InitialAdminSeedResult
{
    NotNeeded,
    Created,
    NotConfigured,
    Failed
}

/// <summary>Creates the first administrator on a database with no accounts (D18).</summary>
public static class InitialAdminAccount
{
    public const string Username = "admin";

    public static InitialAdminSeedResult SeedIfEmpty(IFaceDatabase database, InitialAdminPasswordFile file, ILogger logger)
    {
        if (database.GetUsers().Any())
            return InitialAdminSeedResult.NotNeeded;

        if (file.FilePath == null)
        {
            logger.LogError(
                "No dashboard accounts exist and {Setting} is not set, so no administrator was created. " +
                "Set it (see docs/DEPLOYMENT.md) and restart.", InitialAdminPasswordFile.FolderSetting);
            return InitialAdminSeedResult.NotConfigured;
        }

        var admin = new User
        {
            Username = Username,
            DisplayName = "System Administrator",
            Role = "Admin",
            IsActive = true,
            MustChangePassword = true,
            CreatedUtc = DateTime.UtcNow
        };
        string password = PasswordPolicy.GenerateTemporary(20);
        admin.PasswordHash = new PasswordHasher<User>().HashPassword(admin, password);

        // The file first: an administrator nobody can sign in as is worse
        // than none (the next start tries again).
        if (!file.TryWrite(admin.Username, password, admin.CreatedUtc, out string? error))
        {
            logger.LogError("No administrator was created: the one-time password file could not be written ({Error}).", error);
            return InitialAdminSeedResult.Failed;
        }

        if (database.SaveUser(admin) <= 0)
        {
            file.RemoveFor(admin.Username);
            logger.LogError("No administrator was created: the account could not be saved.");
            return InitialAdminSeedResult.Failed;
        }

        database.SaveAuditEntry(new AuditEntry
        {
            Username = "system",
            Action = AuditActions.DefaultAdminSeeded,
            Target = admin.Username,
            Details = "empty Users table; random one-time password written to the initial-admin file; first sign-in must change it"
        });
        logger.LogWarning(
            "No dashboard accounts existed: created administrator '{Username}'. Its one-time password is in {File} " +
            "(readable only by this Windows account and SYSTEM). Sign in and change it; the file is then deleted.",
            admin.Username, file.FilePath);
        return InitialAdminSeedResult.Created;
    }
}
