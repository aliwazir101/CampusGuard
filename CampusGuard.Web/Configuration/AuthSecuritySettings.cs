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
}
