using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace CampusGuard.Web.Services;

/// <summary>
/// OPS-2 D17: /eventHub is PUBLISHER-ONLY. The only client is the VisionWorker, which
/// presents the shared key (<see cref="EventHubKeyProvider"/>) in the
/// <c>X-CampusGuard-EventKey</c> header on every request (negotiate, WebSocket,
/// long polling). Anything else - an anonymous browser, a signed-in dashboard cookie,
/// a wrong key, a key in the query string - gets a plain 401 before any SignalR
/// connection id exists. Dashboard pages never connect to the hub: they read the
/// in-process, scope-filtered <see cref="LiveEventFeed"/>.
/// </summary>
public static class EventPublisher
{
    /// <summary>Authentication scheme of the Worker's hub connection.</summary>
    public const string Scheme = "CampusGuardEventPublisher";

    /// <summary>Authorization policy of the hub (this scheme only, publisher claim).</summary>
    public const string Policy = "CampusGuardEventPublisher";

    /// <summary>The only place the key is accepted (never the query string).</summary>
    public const string HeaderName = "X-CampusGuard-EventKey";

    /// <summary>Claim carried by a principal this scheme authenticated.</summary>
    public const string ClaimType = "campusguard:event-publisher";

    public const string HubPath = "/eventHub";

    public static AuthenticationBuilder AddEventPublisher(this AuthenticationBuilder builder)
    {
        builder.Services.TryAddSingleton<EventPublisherRejectionLog>();
        return builder.AddScheme<AuthenticationSchemeOptions, EventPublisherAuthenticationHandler>(Scheme, displayName: null, _ => { });
    }

    public static void AddEventPublisherPolicy(this AuthorizationOptions options) =>
        options.AddPolicy(Policy, new AuthorizationPolicyBuilder(Scheme)
            .RequireAuthenticatedUser()
            .RequireClaim(ClaimType)
            .Build());

    /// <summary>Maps the hub behind the publisher policy (the hub class carries it too).</summary>
    public static IEndpointConventionBuilder MapEventPublisherHub(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapHub<EventHub>(HubPath).RequireAuthorization(Policy);

    public static bool IsPublisher(ClaimsPrincipal? user) =>
        user?.Identity?.IsAuthenticated == true &&
        string.Equals(user.Identity.AuthenticationType, Scheme, StringComparison.Ordinal) &&
        user.HasClaim(c => c.Type == ClaimType);

    /// <summary>Constant-time comparison; a length difference returns false without throwing.</summary>
    internal static bool KeysMatch(string? presented, string expected)
    {
        if (string.IsNullOrEmpty(presented))
            return false;

        byte[] a = Encoding.UTF8.GetBytes(presented);
        byte[] b = Encoding.UTF8.GetBytes(expected);
        return CryptographicOperations.FixedTimeEquals(a, b);
    }
}

/// <summary>
/// Authenticates the Worker by the shared hub key in the request header. Missing
/// header: no result (the policy then challenges). No key configured: the hub is
/// closed (fail-safe, logged once). The challenge is a plain 401 - no sign-in
/// redirect and no status-code page. Rejections are logged with the remote address,
/// at most once a minute per address; the key itself is never logged.
/// </summary>
public sealed class EventPublisherAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private readonly EventHubKeyProvider _keys;
    private readonly EventPublisherRejectionLog _rejections;

    public EventPublisherAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        EventHubKeyProvider keys,
        EventPublisherRejectionLog rejections)
        : base(options, logger, encoder)
    {
        _keys = keys;
        _rejections = rejections;
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var presented = Request.Headers[EventPublisher.HeaderName];
        if (presented.Count == 0)
            return Task.FromResult(AuthenticateResult.NoResult());

        string? expected = _keys.Key;
        if (string.IsNullOrWhiteSpace(expected))
        {
            if (_rejections.FirstMissingKey())
            {
                Logger.LogError(
                    "No EventHub key is available - the live event hub is CLOSED " +
                    "(fail-safe). Set EventHub:SharedKeyFile (services) or EventHub:SharedKey, " +
                    "and the Worker's BroadcastSettings:EventHubKeyFile or EventHubKey to the " +
                    "same key. Dashboards show Polling until then.");
            }
            return Task.FromResult(AuthenticateResult.Fail("The event hub has no key."));
        }

        // Exactly one header value; two values are never a valid publisher.
        if (presented.Count != 1 || !EventPublisher.KeysMatch(presented[0], expected))
            return Task.FromResult(AuthenticateResult.Fail("Invalid event hub key."));

        var identity = new ClaimsIdentity(
            new[]
            {
                new Claim(ClaimTypes.Name, "vision-worker"),
                new Claim(EventPublisher.ClaimType, "true")
            },
            EventPublisher.Scheme);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), EventPublisher.Scheme);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Reject(StatusCodes.Status401Unauthorized);
        return Task.CompletedTask;
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Reject(StatusCodes.Status403Forbidden);
        return Task.CompletedTask;
    }

    private void Reject(int statusCode)
    {
        // UseStatusCodePagesWithReExecute would re-run /not-found, a signed-in page,
        // and turn this answer into a sign-in redirect: the hub answers the bare code.
        var statusCodePages = Context.Features.Get<IStatusCodePagesFeature>();
        if (statusCodePages is not null)
            statusCodePages.Enabled = false;
        Response.StatusCode = statusCode;

        string remote = Context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        if (_rejections.ShouldLog(remote))
        {
            Logger.LogWarning(
                "EventHub request rejected ({StatusCode}, missing or invalid key) from {RemoteIp}.",
                statusCode, remote);
        }
    }
}

/// <summary>
/// Keeps the hub's rejection log readable: one line per remote address per minute,
/// and the closed-hub error once per process (a singleton, per host).
/// </summary>
public sealed class EventPublisherRejectionLog
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, long> _lastLogged = new(StringComparer.Ordinal);
    private int _missingKeyLogged;

    public bool FirstMissingKey() => Interlocked.Exchange(ref _missingKeyLogged, 1) == 0;

    public bool ShouldLog(string remote)
    {
        long now = Environment.TickCount64;
        long last = _lastLogged.GetOrAdd(remote, long.MinValue);
        if (last != long.MinValue && now - last < (long)Interval.TotalMilliseconds)
            return false;
        if (!_lastLogged.TryUpdate(remote, now, last))
            return false;
        if (_lastLogged.Count > 1024)
            _lastLogged.Clear();
        return true;
    }
}
