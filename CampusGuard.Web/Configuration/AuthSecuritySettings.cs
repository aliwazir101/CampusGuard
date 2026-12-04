namespace CampusGuard.Web.Configuration;

/// <summary>
/// Login hardening knobs (appsettings section "AuthSecurity"). Two
/// separate defenses on purpose: a per-ACCOUNT lockout (stops slow,
/// distributed guessing against one username, survives IP switching)
/// and a per-IP request budget on the login endpoint (stops volumetric
/// brute force from one address).
/// </summary>
public class AuthSecuritySettings
{
    /// <summary>Configuration section name in appsettings.json.</summary>
    public const string SectionName = "AuthSecurity";

    /// <summary>
    /// Failed attempts for ONE account within FailedLoginWindowMinutes
    /// before further attempts are blocked. The window slides: the
    /// account frees itself as old failures age out (no manual unlock
    /// needed) and a successful login clears the counter.
    /// </summary>
    public int MaxFailedLogins { get; set; } = 5;

    /// <summary>Sliding window, in minutes, for MaxFailedLogins.</summary>
    public int FailedLoginWindowMinutes { get; set; } = 15;

    /// <summary>
    /// Login POST requests allowed per client IP per minute. Rejected
    /// requests never reach the database or the password hasher.
    /// </summary>
    public int LoginRequestsPerMinutePerIp { get; set; } = 10;

    /// <summary>
    /// SEC-1 D16: minutes between database checks of a sign-in cookie (role,
    /// active flag, password stamp). A change made in this dashboard is
    /// picked up at the next request; this interval bounds everything else.
    /// </summary>
    public int CookieRevalidationMinutes { get; set; } = 5;

    /// <summary>SEC-1 D16: minutes between database checks of a live dashboard circuit.</summary>
    public int CircuitRevalidationMinutes { get; set; } = 1;

    /// <summary>
    /// SEC-1 D18: folder for the first administrator's one-time password file,
    /// written only when the Users table is empty. Production sets it under
    /// D:\CampusGuardRuntime\secrets; empty in Development = a Secrets folder
    /// beside the data folder.
    /// </summary>
    public string InitialAdminPasswordFolder { get; set; } = "";
}
