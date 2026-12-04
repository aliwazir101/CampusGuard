using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Web.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.Extensions.Options;

namespace CampusGuard.Web.Services;

public enum SessionVerdictKind
{
    /// <summary>The session still matches the account.</summary>
    Valid,

    /// <summary>The account is fine but its role, name or forced-change flag changed: re-issue the claims.</summary>
    Refresh,

    /// <summary>The account is gone, replaced, deactivated or has a new password: end the session.</summary>
    Reject
}

public sealed record SessionVerdict(SessionVerdictKind Kind, string Reason);

/// <summary>
/// SEC-1 D16: a signed-in session is only as good as the account behind it.
/// The cookie is re-checked against the database every
/// <see cref="AuthSecuritySettings.CookieRevalidationMinutes"/> minutes (at
/// once after a change made in this process), a live Blazor circuit every
/// <see cref="AuthSecuritySettings.CircuitRevalidationMinutes"/> minutes, and
/// every command reads the actor's role from the database
/// (<see cref="WebCurrentActor"/>). A password change ends every other session
/// through the password stamp claim.
/// </summary>
public static class AccountSession
{
    public const string UserIdClaim = "UserId";
    public const string MustChangePasswordClaim = "MustChangePassword";
    public const string PasswordStampClaim = "cg:pwstamp";

    /// <summary>Authentication-properties item: when the cookie was last checked against the database (UTC, round-trip format).</summary>
    public const string CheckedItem = ".cg.checked";

    public static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(8);

    /// <summary>The cookie principal for <paramref name="user"/>, built from the database row.</summary>
    public static ClaimsPrincipal CreatePrincipal(User user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, user.Username),
            new(ClaimTypes.GivenName, user.DisplayName ?? string.Empty),
            new(ClaimTypes.Role, user.Role ?? string.Empty),
            new(UserIdClaim, user.Id.ToString(CultureInfo.InvariantCulture)),
            new(MustChangePasswordClaim, user.MustChangePassword ? "true" : "false"),
            new(PasswordStampClaim, PasswordStamp(user.PasswordHash))
        };

        return new ClaimsPrincipal(
            new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
    }

    /// <summary>Sign-in properties: persistent 8-hour cookie, checked against the database now.</summary>
    public static AuthenticationProperties NewSignInProperties(DateTimeOffset now)
    {
        var properties = new AuthenticationProperties
        {
            IsPersistent = true,
            ExpiresUtc = now.Add(SessionLifetime),
            RedirectUri = "/"
        };
        properties.Items[CheckedItem] = now.ToString("O", CultureInfo.InvariantCulture);
        return properties;
    }

    /// <summary>
    /// A short fingerprint of the stored password hash. It changes with every
    /// password change, which ends the other sessions of that account. The
    /// hash itself never leaves the database.
    /// </summary>
    public static string PasswordStamp(string? passwordHash) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(passwordHash ?? string.Empty)))[..16];

    /// <summary>Compares a session principal with the account row the database holds now.</summary>
    public static SessionVerdict Evaluate(ClaimsPrincipal? principal, User? user)
    {
        string? name = principal?.Identity?.IsAuthenticated == true ? principal.Identity.Name : null;
        if (principal == null || string.IsNullOrEmpty(name))
            return new(SessionVerdictKind.Reject, "not signed in");

        if (user == null)
            return new(SessionVerdictKind.Reject, "account not found");

        if (principal.FindFirst(UserIdClaim)?.Value != user.Id.ToString(CultureInfo.InvariantCulture))
            return new(SessionVerdictKind.Reject, "account replaced");

        if (!user.IsActive)
            return new(SessionVerdictKind.Reject, "account deactivated");

        if (principal.FindFirst(PasswordStampClaim)?.Value != PasswordStamp(user.PasswordHash))
            return new(SessionVerdictKind.Reject, "password changed");

        bool unchanged =
            string.Equals(principal.FindFirst(ClaimTypes.Role)?.Value, user.Role, StringComparison.Ordinal) &&
            string.Equals(principal.FindFirst(ClaimTypes.GivenName)?.Value ?? string.Empty, user.DisplayName ?? string.Empty, StringComparison.Ordinal) &&
            (principal.FindFirst(MustChangePasswordClaim)?.Value == "true") == user.MustChangePassword;

        return unchanged
            ? new(SessionVerdictKind.Valid, "unchanged")
            : new(SessionVerdictKind.Refresh, "account details changed");
    }

    /// <summary>
    /// The acting account for a command: the session's user as the database
    /// holds it now. A session the database no longer backs gets no role.
    /// </summary>
    public static CurrentActor ResolveActor(ClaimsPrincipal? principal, IFaceDatabase database)
    {
        string? name = principal?.Identity?.IsAuthenticated == true ? principal.Identity.Name : null;
        if (string.IsNullOrEmpty(name))
            return CurrentActor.Anonymous;

        User? user;
        try
        {
            user = database.GetUserByUsername(name);
        }
        catch (Exception)
        {
            return new CurrentActor(name, string.Empty);
        }

        if (Evaluate(principal, user).Kind == SessionVerdictKind.Reject)
            return new CurrentActor(name, string.Empty);

        return new CurrentActor(user!.Username, user.Role ?? string.Empty,
            PasswordChangePending: user.MustChangePassword);
    }

    /// <summary>Cookie <c>OnValidatePrincipal</c>: re-check the account when the last check is due.</summary>
    public static async Task ValidateCookieAsync(CookieValidatePrincipalContext context)
    {
        var principal = context.Principal;
        string? name = principal?.Identity?.IsAuthenticated == true ? principal.Identity.Name : null;
        if (principal == null || string.IsNullOrEmpty(name))
        {
            context.RejectPrincipal();
            return;
        }

        var services = context.HttpContext.RequestServices;
        var settings = services.GetRequiredService<IOptions<AuthSecuritySettings>>().Value;
        var events = services.GetRequiredService<UserSecurityEvents>();
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("CampusGuard.Web.AccountSession");
        DateTimeOffset now = events.UtcNow;

        if (!IsCheckDue(context.Properties, name, now, settings, events))
            return;

        var database = services.GetRequiredService<IFaceDatabase>();
        User? user;
        try
        {
            user = database.GetUserByUsername(name);
        }
        catch (Exception ex)
        {
            // Fail closed for this request; the cookie is kept so a transient
            // database error does not sign everybody out.
            logger.LogWarning("Session check for {Username} failed ({ErrorType}); request treated as signed out.",
                name, ex.GetType().Name);
            context.RejectPrincipal();
            return;
        }

        var verdict = Evaluate(principal, user);
        if (verdict.Kind == SessionVerdictKind.Reject)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            if (events.ShouldRecordRevocation(name, verdict.Reason))
            {
                logger.LogInformation("Session of {Username} ended: {Reason}.", name, verdict.Reason);
                database.SaveAuditEntry(new AuditEntry
                {
                    Username = name,
                    Action = AuditActions.SessionRevoked,
                    Target = name,
                    Details = verdict.Reason
                });
            }

            return;
        }

        if (verdict.Kind == SessionVerdictKind.Refresh)
            context.ReplacePrincipal(CreatePrincipal(user!));

        context.Properties.Items[CheckedItem] = now.ToString("O", CultureInfo.InvariantCulture);
        context.ShouldRenew = true;
    }

    /// <summary>True when the cookie's last database check is older than the interval, missing, or predates a change to the account.</summary>
    public static bool IsCheckDue(
        AuthenticationProperties properties,
        string username,
        DateTimeOffset now,
        AuthSecuritySettings settings,
        UserSecurityEvents events)
    {
        if (!properties.Items.TryGetValue(CheckedItem, out string? raw) ||
            !DateTimeOffset.TryParseExact(raw, "O", CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out DateTimeOffset checkedAt))
            return true;

        TimeSpan interval = TimeSpan.FromMinutes(Math.Max(1, settings.CookieRevalidationMinutes));
        return now - checkedAt >= interval || events.ChangedSince(username, checkedAt);
    }

    /// <summary>
    /// Circuit revalidation: true keeps the circuit. Anything but an unchanged
    /// account ends it, and marks the account so the cookie is re-checked on
    /// the reload that follows.
    /// </summary>
    public static bool KeepCircuit(
        ClaimsPrincipal principal,
        IFaceDatabase database,
        UserSecurityEvents events,
        ILogger logger)
    {
        string? name = principal.Identity?.IsAuthenticated == true ? principal.Identity.Name : null;
        if (string.IsNullOrEmpty(name))
            return true;

        SessionVerdict verdict;
        try
        {
            verdict = Evaluate(principal, database.GetUserByUsername(name));
        }
        catch (Exception ex)
        {
            verdict = new(SessionVerdictKind.Reject, "check failed (" + ex.GetType().Name + ")");
        }

        if (verdict.Kind == SessionVerdictKind.Valid)
            return true;

        events.Touch(name);
        logger.LogInformation("Dashboard circuit of {Username} ended at revalidation: {Reason}.", name, verdict.Reason);
        return false;
    }
}

/// <summary>
/// In-process record of account changes (role, activation, password), so the
/// next request of an affected session re-checks the database at once instead
/// of waiting for the 5-minute cookie interval. In memory by design, like the
/// login throttle: the interval still bounds a missed signal.
/// </summary>
public sealed class UserSecurityEvents
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _changed = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _recorded = new(StringComparer.Ordinal);
    private readonly TimeProvider _time;

    public UserSecurityEvents(TimeProvider time) => _time = time;

    public DateTimeOffset UtcNow => _time.GetUtcNow();

    /// <summary>Marks the account as changed now.</summary>
    public void Touch(string? username)
    {
        if (!string.IsNullOrWhiteSpace(username))
            _changed[username.Trim()] = _time.GetUtcNow();
    }

    public bool ChangedSince(string username, DateTimeOffset since) =>
        _changed.TryGetValue(username.Trim(), out DateTimeOffset at) && at >= since;

    /// <summary>One audit row per account and reason per minute (parallel requests carry the same cookie).</summary>
    public bool ShouldRecordRevocation(string username, string reason)
    {
        string key = username.Trim().ToUpperInvariant() + "|" + reason;
        DateTimeOffset now = _time.GetUtcNow();
        if (_recorded.TryGetValue(key, out DateTimeOffset last) && now - last < TimeSpan.FromMinutes(1))
            return false;

        _recorded[key] = now;
        return true;
    }
}

/// <summary>The Web's <see cref="ICurrentActor"/>: the circuit's (or request's) user, read from the database.</summary>
public sealed class WebCurrentActor : ICurrentActor
{
    private readonly AuthenticationStateProvider _authentication;
    private readonly IHttpContextAccessor _http;
    private readonly IFaceDatabase _database;

    public WebCurrentActor(
        AuthenticationStateProvider authentication,
        IHttpContextAccessor http,
        IFaceDatabase database)
    {
        _authentication = authentication;
        _http = http;
        _database = database;
    }

    public async Task<CurrentActor> GetAsync(CancellationToken cancellationToken = default)
    {
        ClaimsPrincipal? principal;
        try
        {
            principal = (await _authentication.GetAuthenticationStateAsync()).User;
        }
        catch (InvalidOperationException)
        {
            // Outside a circuit (a minimal-API endpoint): the request's user.
            principal = _http.HttpContext?.User;
        }

        return AccountSession.ResolveActor(principal, _database);
    }
}

/// <summary>Ends a live circuit within a minute of its account changing in the database.</summary>
public sealed class RevalidatingAccountStateProvider : RevalidatingServerAuthenticationStateProvider
{
    private readonly IFaceDatabase _database;
    private readonly UserSecurityEvents _events;
    private readonly ILogger _logger;
    private readonly TimeSpan _interval;

    public RevalidatingAccountStateProvider(
        ILoggerFactory loggerFactory,
        IFaceDatabase database,
        UserSecurityEvents events,
        IOptions<AuthSecuritySettings> settings)
        : base(loggerFactory)
    {
        _database = database;
        _events = events;
        _logger = loggerFactory.CreateLogger("CampusGuard.Web.AccountSession");
        _interval = TimeSpan.FromMinutes(Math.Max(1, settings.Value.CircuitRevalidationMinutes));
    }

    protected override TimeSpan RevalidationInterval => _interval;

    protected override Task<bool> ValidateAuthenticationStateAsync(
        AuthenticationState authenticationState,
        CancellationToken cancellationToken) =>
        Task.FromResult(AccountSession.KeepCircuit(authenticationState.User, _database, _events, _logger));
}

/// <summary>
/// "Must change password" on the server (SEC-1 addition 4): while the flag is
/// set, every endpoint that needs a signed-in user is refused, except the
/// change-password page, the Blazor hub it runs on, and sign-in/out. Inside a
/// circuit, MustChangePasswordGate does the same for in-app navigation.
/// </summary>
public static class PasswordChangeGate
{
    public enum Decision
    {
        Allow,
        RedirectToChangePassword,
        Forbid
    }

    public const string ChangePasswordPath = "/change-password";

    private static readonly string[] AllowedPrefixes =
    {
        ChangePasswordPath, "/_blazor", "/_framework", "/login", "/login-endpoint", "/logout"
    };

    public static bool MustChange(ClaimsPrincipal? user) =>
        user?.Identity?.IsAuthenticated == true &&
        user.FindFirst(AccountSession.MustChangePasswordClaim)?.Value == "true";

    public static Decision Decide(ClaimsPrincipal? user, PathString path, string method, bool endpointRequiresSignIn)
    {
        if (!MustChange(user) || !endpointRequiresSignIn)
            return Decision.Allow;

        foreach (string prefix in AllowedPrefixes)
        {
            if (path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase))
                return Decision.Allow;
        }

        return HttpMethods.IsGet(method) || HttpMethods.IsHead(method)
            ? Decision.RedirectToChangePassword
            : Decision.Forbid;
    }

    /// <summary>True when the endpoint needs a signed-in user (static assets and the sign-in page do not).</summary>
    public static bool RequiresSignIn(Endpoint? endpoint)
    {
        if (endpoint == null || endpoint.Metadata.GetMetadata<IAllowAnonymous>() != null)
            return false;

        return endpoint.Metadata.GetMetadata<IAuthorizeData>() != null ||
               endpoint.Metadata.GetMetadata<AuthorizationPolicy>() != null;
    }

    public static IApplicationBuilder UsePasswordChangeGate(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            switch (Decide(context.User, context.Request.Path, context.Request.Method,
                        RequiresSignIn(context.GetEndpoint())))
            {
                case Decision.RedirectToChangePassword:
                    context.Response.Redirect(ChangePasswordPath);
                    return;
                case Decision.Forbid:
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
            }

            await next(context);
        });
}
