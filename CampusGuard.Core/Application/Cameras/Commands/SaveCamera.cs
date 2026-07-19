using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Cameras.Queries;

namespace CampusGuard.Core.Application.Cameras.Commands;

public record SaveCameraCommand(CameraDto Camera, string? PerformedBy = null) : IRequest<int>;

public class SaveCameraCommandHandler : IRequestHandler<SaveCameraCommand, int>
{
    private static readonly string[] ValidPurposes = { "Face", "Plate", "Both" };
    private static readonly string[] ValidDirections = { "Entry", "Exit" };

    private readonly IFaceDatabase _database;

    public SaveCameraCommandHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<int> Handle(SaveCameraCommand request, CancellationToken cancellationToken)
    {
        var dto = request.Camera;

        if (string.IsNullOrWhiteSpace(dto.Name))
            throw new ArgumentException("Camera name is required.");

        if (string.IsNullOrWhiteSpace(dto.Source))
            throw new ArgumentException(
                "Camera source is required: a device index like \"0\" for USB, or an rtsp:// URL for IP cameras.");

        if (!ValidPurposes.Contains(dto.Purpose))
            throw new ArgumentException("Purpose must be Face, Plate or Both.");

        if (!ValidDirections.Contains(dto.Direction))
            throw new ArgumentException("Direction must be Entry or Exit.");

        if (!CameraOperationalPurpose.IsValid(dto.OperationalPurpose))
            throw new ArgumentException(
                "OperationalPurpose must be one of: " +
                string.Join(", ", CameraOperationalPurpose.All) + ".");

        // Guard the core principle at the write path too: only cameras
        // whose role is a controlled entry/exit point may be flagged as
        // an Entry/Exit source. A corridor camera cannot opt in.
        bool entryExitCapableRole =
            dto.OperationalPurpose == CameraOperationalPurpose.FaceAccess ||
            dto.OperationalPurpose == CameraOperationalPurpose.AiEntryExit;

        if (dto.IsEntryExitSource && !entryExitCapableRole)
            throw new ArgumentException(
                "IsEntryExitSource is only allowed for FaceAccess or AiEntryExit cameras. " +
                "Normal cameras create observations, not Entry/Exit events.");

        int id = _database.SaveCamera(new CameraDevice
        {
            Id = dto.Id,
            Name = dto.Name.Trim(),
            Source = dto.Source.Trim(),
            Enabled = dto.Enabled,
            ShowPreview = dto.ShowPreview,
            Direction = dto.Direction,
            Purpose = dto.Purpose,
            OperationalPurpose = dto.OperationalPurpose,
            IsEntryExitSource = dto.IsEntryExitSource,
            AssociatedAccessPointId = (dto.AssociatedAccessPointId ?? "").Trim(),
            DoorControllerId = (dto.DoorControllerId ?? "").Trim(),
            RestrictedAreaId = dto.OperationalPurpose == CameraOperationalPurpose.RestrictedArea
                ? dto.RestrictedAreaId
                : null
        });

        if (id <= 0)
            throw new InvalidOperationException(
                "The database is unavailable - the camera was NOT saved. " +
                "Check the DatabasePath in appsettings (missing drive?) and " +
                "restart both apps.");

        _database.SaveAuditEntry(new AuditEntry
        {
            Username = request.PerformedBy ?? "system",
            Action = dto.Id == 0 ? "CameraCreated" : "CameraUpdated",
            Target = dto.Name.Trim(),
            Details = $"purpose={dto.Purpose}, direction={dto.Direction}, enabled={dto.Enabled}"
        });

        return Task.FromResult(id);
    }
}
