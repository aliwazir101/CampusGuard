using Microsoft.AspNetCore.SignalR;
using CampusGuard.Core.Application.AccessLogs.Queries;

namespace CampusGuard.Web.Services;

public class EventHub : Hub
{
    public async Task SendAccessEvent(AccessLogDto log)
    {
        await Clients.All.SendAsync("ReceiveAccessEvent", log);
    }
}
