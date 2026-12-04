using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.SignalR;
using CampusGuard.Core.Application.AccessLogs.Queries;
using CampusGuard.Core.Application.Vehicles.Queries;

namespace CampusGuard.Web.Services;

/// <summary>
/// Live event relay between the VisionWorker and the dashboard circuits.
///
/// SECURITY (Issue #2): every connection must present the shared key
/// (EventHubKeyProvider: EventHub:SharedKey, or the key-ring-protected
/// EventHub:SharedKeyFile under the Windows service, OPS-2) - via the
/// X-CampusGuard-EventKey header (used by the
/// worker and by the dashboard's own server-side circuits) or an eventKey
/// query parameter (reserved for future browser-side clients). Before this
/// gate the hub was anonymous: any LAN client could both receive the full
/// event feed AND inject fake events onto every operator dashboard.
///
/// The check runs in OnConnectedAsync, which SignalR completes BEFORE
/// dispatching any hub method invocation, so an unauthenticated connection
/// can neither send nor receive. Fail-closed: no configured key means the
/// hub rejects everything (and says so once in the log) - dashboards fall
/// back to their existing polling, nothing else breaks.
/// </summary>
public class EventHub : Hub
{
    private const string HeaderName = "X-CampusGuard-EventKey";
    private const string QueryName = "eventKey";

    private readonly ILogger<EventHub> _logger;
    private readonly string? _sharedKey;

    private static int _misconfigLogged;

    public EventHub(EventHubKeyProvider keys, ILogger<EventHub> logger)
    {
        _logger = logger;
        _sharedKey = keys.Key;
    }

    public override async Task OnConnectedAsync()
    {
        if (string.IsNullOrWhiteSpace(_sharedKey))
        {
            if (Interlocked.Exchange(ref _misconfigLogged, 1) == 0)
            {
                _logger.LogError(
                    "No EventHub key is available - the live event hub is CLOSED " +
                    "(fail-safe). Set EventHub:SharedKeyFile (services) or EventHub:SharedKey, " +
                    "and the Worker's BroadcastSettings:EventHubKeyFile or EventHubKey to the " +
                    "same key. Dashboards fall back to polling.");
            }
            Context.Abort();
            return;
        }

        var http = Context.GetHttpContext();
        string? presented = http?.Request.Headers[HeaderName].FirstOrDefault();
        if (string.IsNullOrEmpty(presented))
            presented = http?.Request.Query[QueryName].FirstOrDefault();

        if (!KeysMatch(presented, _sharedKey))
        {
            // Log the source, never the presented key material.
            _logger.LogWarning(
                "EventHub connection rejected (missing/invalid key) from {RemoteIp}.",
                http?.Connection.RemoteIpAddress?.ToString() ?? "unknown");
            Context.Abort();
            return;
        }

        await base.OnConnectedAsync();
    }

    private static bool KeysMatch(string? presented, string expected)
    {
        if (string.IsNullOrEmpty(presented))
            return false;

        // Constant-time comparison; FixedTimeEquals returns false for
        // different lengths without throwing (length is not secret here).
        byte[] a = Encoding.UTF8.GetBytes(presented);
        byte[] b = Encoding.UTF8.GetBytes(expected);
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    public async Task SendAccessEvent(AccessLogDto log)
    {
        await Clients.All.SendAsync("ReceiveAccessEvent", log);
    }

    public async Task SendPlateEvent(PlateEventDto plateEvent)
    {
        await Clients.All.SendAsync("ReceivePlateEvent", plateEvent);
    }
}
