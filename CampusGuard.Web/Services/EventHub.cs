using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using CampusGuard.Core.Application.AccessLogs.Queries;
using CampusGuard.Core.Application.Vehicles.Queries;

namespace CampusGuard.Web.Services;

/// <summary>
/// The VisionWorker's way IN to the dashboard (OPS-2 D17): publisher-only.
///
/// Only the Worker connects. Every request (negotiate, WebSocket, long polling) must
/// carry the shared key in the X-CampusGuard-EventKey header; the
/// CampusGuardEventPublisher scheme checks it before SignalR creates a connection
/// (anonymous or wrong key = 401, no connection id). The key is never accepted
/// from the query string.
///
/// The hub never sends to a client: nothing goes back to the Worker or to anyone
/// else. Each event goes to the in-process <see cref="LiveEventFeed"/>, which hands
/// it only to dashboard circuits whose current database scope allows it. Before
/// OPS-2 every key holder (and, before Issue #2, anyone on the LAN) received the
/// full, unscoped feed.
/// </summary>
[Authorize(Policy = EventPublisher.Policy)]
public class EventHub : Hub
{
    private readonly LiveEventFeed _feed;
    private readonly ILogger<EventHub> _logger;

    public EventHub(LiveEventFeed feed, ILogger<EventHub> logger)
    {
        _feed = feed;
        _logger = logger;
    }

    public override async Task OnConnectedAsync()
    {
        // The endpoint policy already refused anyone else; fail closed if it ever did not.
        if (!EventPublisher.IsPublisher(Context.User))
        {
            _logger.LogWarning("EventHub connection without the publisher identity was aborted.");
            Context.Abort();
            return;
        }

        _feed.PublisherConnected(Context.ConnectionId);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        _feed.PublisherDisconnected(Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }

    public Task SendAccessEvent(AccessLogDto log)
    {
        _feed.PublishAccessEvent(log);
        return Task.CompletedTask;
    }

    public Task SendPlateEvent(PlateEventDto plateEvent)
    {
        _feed.PublishPlateEvent(plateEvent);
        return Task.CompletedTask;
    }
}
