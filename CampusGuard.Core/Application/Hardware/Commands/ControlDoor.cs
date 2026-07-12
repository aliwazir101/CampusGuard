using CampusGuard.Core.Domain.Hardware;
using CampusGuard.Core.Application.Common;

namespace CampusGuard.Core.Application.Hardware.Commands;

public record ControlDoorCommand(string DoorId, bool Open) : IRequest<bool>;

public class ControlDoorCommandHandler : IRequestHandler<ControlDoorCommand, bool>
{
    private readonly IHardwareRegistry _hardwareRegistry;

    public ControlDoorCommandHandler(IHardwareRegistry hardwareRegistry)
    {
        _hardwareRegistry = hardwareRegistry;
    }

    public async Task<bool> Handle(ControlDoorCommand request, CancellationToken cancellationToken)
    {
        var door = _hardwareRegistry.GetAdapter(request.DoorId) as IDoorControllerAdapter;
        
        if (door == null)
            return false;

        return request.Open 
            ? await door.OpenDoorAsync() 
            : await door.CloseDoorAsync();
    }
}
