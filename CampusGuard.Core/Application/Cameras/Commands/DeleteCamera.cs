using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Common;

namespace CampusGuard.Core.Application.Cameras.Commands;

[RequiresRole(AccessControl.Admin)]
public record DeleteCameraCommand(int Id, string? PerformedBy = null) : IRequest<bool>, IAuthorizedRequest;

public class DeleteCameraCommandHandler : IRequestHandler<DeleteCameraCommand, bool>
{
    private readonly IFaceDatabase _database;

    public DeleteCameraCommandHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<bool> Handle(DeleteCameraCommand request, CancellationToken cancellationToken)
    {
        var target = _database.GetCameras().FirstOrDefault(c => c.Id == request.Id);
        _database.DeleteCamera(request.Id);

        _database.SaveAuditEntry(new AuditEntry
        {
            Username = request.PerformedBy ?? "system",
            Action = "CameraDeleted",
            Target = target?.Name ?? $"camera #{request.Id}"
        });

        return Task.FromResult(true);
    }
}
