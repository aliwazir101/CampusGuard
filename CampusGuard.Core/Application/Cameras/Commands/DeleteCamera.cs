using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Common;

namespace CampusGuard.Core.Application.Cameras.Commands;

public record DeleteCameraCommand(int Id) : IRequest<bool>;

public class DeleteCameraCommandHandler : IRequestHandler<DeleteCameraCommand, bool>
{
    private readonly IFaceDatabase _database;

    public DeleteCameraCommandHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<bool> Handle(DeleteCameraCommand request, CancellationToken cancellationToken)
    {
        _database.DeleteCamera(request.Id);
        return Task.FromResult(true);
    }
}
