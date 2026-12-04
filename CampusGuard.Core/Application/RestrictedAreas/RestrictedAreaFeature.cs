using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.RestrictedAreas;

/// <summary>
/// One restricted zone with its authorization list and the cameras
/// currently watching it. Default-deny: only MemberPersonIds may be
/// seen inside without raising a violation.
/// </summary>
public record RestrictedAreaDto(
    int Id,
    string Name,
    string Description,
    bool Enabled,
    List<int> MemberPersonIds,
    List<string> MemberNames,
    List<string> CameraNames
);

public record GetRestrictedAreasQuery() : IRequest<List<RestrictedAreaDto>>;

public class GetRestrictedAreasQueryHandler : IRequestHandler<GetRestrictedAreasQuery, List<RestrictedAreaDto>>
{
    private readonly IFaceDatabase _database;
    public GetRestrictedAreasQueryHandler(IFaceDatabase database) => _database = database;

    public Task<List<RestrictedAreaDto>> Handle(GetRestrictedAreasQuery request, CancellationToken cancellationToken)
    {
        var persons = _database.GetPersons().ToDictionary(p => p.Id, p => p.Name);
        var cameras = _database.GetCameras().ToList();

        var list = _database.GetRestrictedAreas().Select(a =>
        {
            var memberIds = _database.GetRestrictedAreaMembers(a.Id).ToList();
            return new RestrictedAreaDto(
                a.Id, a.Name, a.Description, a.Enabled,
                memberIds,
                memberIds.Select(id => persons.TryGetValue(id, out var n) ? n : $"Person #{id}").ToList(),
                cameras.Where(c => c.RestrictedAreaId == a.Id)
                       .Select(c =>
                       {
                           int i = c.Name.IndexOf(" [", StringComparison.Ordinal);
                           return i > 0 ? c.Name[..i].Trim() : c.Name;
                       })
                       .ToList());
        }).ToList();

        return Task.FromResult(list);
    }
}

/// <summary>
/// Create/update an area AND replace its member list in one call.
/// Members are the whole authorization list (default-deny for the rest).
/// </summary>
[RequiresRole(AccessControl.Admin)]
public record SaveRestrictedAreaCommand(
    int Id,
    string Name,
    string Description,
    bool Enabled,
    List<int> MemberPersonIds,
    List<int> CameraIds,
    string? PerformedBy = null) : IRequest<int>, IAuthorizedRequest;

public class SaveRestrictedAreaCommandHandler : IRequestHandler<SaveRestrictedAreaCommand, int>
{
    private readonly IFaceDatabase _database;
    public SaveRestrictedAreaCommandHandler(IFaceDatabase database) => _database = database;

    public Task<int> Handle(SaveRestrictedAreaCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            throw new ArgumentException("Area name is required.");

        int id = _database.SaveRestrictedArea(new RestrictedArea
        {
            Id = request.Id,
            Name = request.Name.Trim(),
            Description = (request.Description ?? "").Trim(),
            Enabled = request.Enabled
        });

        if (id <= 0)
            throw new InvalidOperationException("The database is unavailable - the area was NOT saved.");

        _database.SetRestrictedAreaMembers(id, request.MemberPersonIds ?? new List<int>());

        // Reconcile which cameras watch this area. Assigning a camera sets
        // its role to RestrictedArea and points it here (its whole view is
        // then restricted); unassigning reverts it to a neutral observer.
        // Routed through the existing SaveCamera write path - no new table
        // or DB method, and the role+area invariant stays satisfied.
        var wanted = new HashSet<int>(request.CameraIds ?? new List<int>());
        foreach (var cam in _database.GetCameras().ToList())
        {
            bool shouldWatch = wanted.Contains(cam.Id);
            bool alreadyHere = cam.RestrictedAreaId == id
                               && cam.OperationalPurpose == CameraOperationalPurpose.RestrictedArea;

            if (shouldWatch && !alreadyHere)
            {
                cam.OperationalPurpose = CameraOperationalPurpose.RestrictedArea;
                cam.RestrictedAreaId = id;
                cam.IsEntryExitSource = false; // a restricted-area camera is not an entry/exit source
                _database.SaveCamera(cam);
            }
            else if (!shouldWatch && cam.RestrictedAreaId == id)
            {
                cam.RestrictedAreaId = null;
                cam.OperationalPurpose = CameraOperationalPurpose.Observation;
                _database.SaveCamera(cam);
            }
        }

        _database.SaveAuditEntry(new AuditEntry
        {
            Username = request.PerformedBy ?? "system",
            Action = request.Id == 0 ? "RestrictedAreaCreated" : "RestrictedAreaUpdated",
            Target = request.Name.Trim(),
            Details = $"{(request.MemberPersonIds?.Count ?? 0)} authorized member(s); {wanted.Count} camera(s); enabled={request.Enabled}."
        });

        return Task.FromResult(id);
    }
}

[RequiresRole(AccessControl.Admin)]
public record DeleteRestrictedAreaCommand(int Id, string? PerformedBy = null) : IRequest<bool>, IAuthorizedRequest;

public class DeleteRestrictedAreaCommandHandler : IRequestHandler<DeleteRestrictedAreaCommand, bool>
{
    private readonly IFaceDatabase _database;
    public DeleteRestrictedAreaCommandHandler(IFaceDatabase database) => _database = database;

    public Task<bool> Handle(DeleteRestrictedAreaCommand request, CancellationToken cancellationToken)
    {
        var target = _database.GetRestrictedAreas().FirstOrDefault(a => a.Id == request.Id);
        _database.DeleteRestrictedArea(request.Id);

        _database.SaveAuditEntry(new AuditEntry
        {
            Username = request.PerformedBy ?? "system",
            Action = "RestrictedAreaDeleted",
            Target = target?.Name ?? $"Area #{request.Id}",
            Details = "Members cleared; watching cameras unlinked."
        });

        return Task.FromResult(true);
    }
}
