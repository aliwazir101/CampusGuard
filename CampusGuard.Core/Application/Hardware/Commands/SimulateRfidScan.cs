using CampusGuard.Core.Application.AccessLogs.Commands;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Common;

namespace CampusGuard.Core.Application.Hardware.Commands;

public record SimulateRfidScanCommand(string CardId, string ReaderId, string Direction) : IRequest<bool>;

public class SimulateRfidScanCommandHandler : IRequestHandler<SimulateRfidScanCommand, bool>
{
    private readonly IFaceDatabase _database;
    private readonly IMediator _mediator;

    public SimulateRfidScanCommandHandler(IFaceDatabase database, IMediator mediator)
    {
        _database = database;
        _mediator = mediator;
    }

    public async Task<bool> Handle(SimulateRfidScanCommand request, CancellationToken cancellationToken)
    {
        // For simulation purposes, we map certain RFID cards to enrolled individuals
        var persons = _database.GetPersons().ToList();
        
        if (persons.Count == 0)
            return false;

        // Map mock card identifiers to persons
        // Card_1 -> first person, Card_2 -> second person, etc.
        int personIndex = request.CardId switch
        {
            "Card_1" => 0,
            "Card_2" => 1,
            "Card_3" => 2,
            _ => -1
        };

        int? personId = null;
        bool isMatch = false;

        if (personIndex >= 0 && personIndex < persons.Count)
        {
            personId = persons[personIndex].Id;
            isMatch = true;
        }

        // Dispatch access event command
        await _mediator.Send(new RecordAccessEventCommand(
            PersonId: personId,
            // No fake UnknownPersons FK - 999 does not exist and the
            // enforced foreign key would reject the insert.
            UnknownPersonId: null,
            CameraId: request.ReaderId, // Reader acts as the camera source ID here
            Similarity: isMatch ? 1.0f : 0.0f,
            IsMatch: isMatch,
            Direction: request.Direction,
            LivenessVerified: true,
            LivenessScore: 1.0f, // RFID has perfect physical liveness
            Category: isMatch ? "Normal" : "Unknown",
            ClipFile: null
        ), cancellationToken);

        return true;
    }
}
