using Microsoft.AspNetCore.SignalR;
using CampusGuard.Core.Application.AccessLogs.Queries;
using CampusGuard.Core.Application.Vehicles.Queries;

namespace CampusGuard.Web.Services;

public class EventHub : Hub
{
    public async Task SendAccessEvent(AccessLogDto log)
    {
        await Clients.All.SendAsync("ReceiveAccessEvent", log);
    }

    public async Task SendPlateEvent(PlateEventDto plateEvent)
    {
        await Clients.All.SendAsync("ReceivePlateEvent", plateEvent);
    }
}
