using CampusGuard.Core.Domain.Hardware;
using CampusGuard.Core.Application.Common;

namespace CampusGuard.Core.Application.Hardware.Commands;

[RequiresRole(AccessControl.Admin)]
public record ControlDoorCommand(string DoorId, bool Open) : IRequest<bool>, IAuthorizedRequest;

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

        if (door == null || !door.IsConnected || door.IsSimulated)
            return false;

        // P8a: direct/manual OPEN bypasses the persisted access decision,
        // correlation version and one-shot command claim. Until a separate
        // audited emergency-override workflow exists, only the atomic access
        // transaction handler may open a relay. A direct CLOSE remains safe.
        if (request.Open)
            return false;

        return await door.CloseDoorAsync();
    }
}
