using CampusGuard.Core.Application.Common;

namespace CampusGuard.Core.Application.Hardware.Commands;

[RequiresRole(AccessControl.Admin)]
public record SimulateRfidScanCommand(string CardId, string ReaderId, string Direction) : IRequest<bool>, IAuthorizedRequest;

/// <summary>
/// Admin testing tool: pushes a SIMULATED credential presentation
/// through the exact pipeline a real reader gateway uses
/// (RecordCredentialScanCommand), so demos exercise production logic.
/// The event is labelled IsSimulated and can therefore never actuate a
/// physical door (DoorAccessPolicy). The old demo mapping
/// (Card_1 => first enrolled person) is GONE: the card id must exist in
/// the Credentials table like any real card - unknown ids record an
/// honest Review, invalid ones an honest Reject + alert.
/// </summary>
public class SimulateRfidScanCommandHandler : IRequestHandler<SimulateRfidScanCommand, bool>
{
    private readonly IMediator _mediator;

    public SimulateRfidScanCommandHandler(IMediator mediator)
    {
        _mediator = mediator;
    }

    public async Task<bool> Handle(SimulateRfidScanCommand request, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new RecordCredentialScanCommand(
            request.CardId, request.ReaderId, request.Direction, IsSimulated: true),
            cancellationToken);

        return result.AccessLogId > 0;
    }
}
