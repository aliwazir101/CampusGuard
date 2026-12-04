using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;

namespace CampusGuard.Core.Application.Users;

/// <summary>
/// Resolves the effective data scope for a username. Fails CLOSED:
/// unknown or deactivated users get the deny-all scope, Admins are
/// unscoped, everyone else gets their stored assignments.
/// </summary>
public record GetUserScopeQuery(string Username) : IRequest<UserScope>;

public class GetUserScopeQueryHandler : IRequestHandler<GetUserScopeQuery, UserScope>
{
    private readonly IFaceDatabase _database;

    public GetUserScopeQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<UserScope> Handle(GetUserScopeQuery request, CancellationToken cancellationToken)
    {
        var user = _database.GetUserByUsername(request.Username);

        if (user == null || !user.IsActive)
            return Task.FromResult(UserScope.Empty);

        if (user.Role == "Admin")
            return Task.FromResult(UserScope.Unscoped);

        return Task.FromResult(new UserScope(
            false,
            _database.GetUserCameras(user.Id),
            _database.GetUserPersons(user.Id)));
    }
}

/// <summary>Raw assignment lists for the admin scope editor.</summary>
public record UserAssignmentsDto(List<string> CameraNames, List<int> PersonIds);

public record GetUserAssignmentsQuery(int UserId) : IRequest<UserAssignmentsDto>;

public class GetUserAssignmentsQueryHandler : IRequestHandler<GetUserAssignmentsQuery, UserAssignmentsDto>
{
    private readonly IFaceDatabase _database;

    public GetUserAssignmentsQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<UserAssignmentsDto> Handle(GetUserAssignmentsQuery request, CancellationToken cancellationToken)
    {
        return Task.FromResult(new UserAssignmentsDto(
            _database.GetUserCameras(request.UserId).ToList(),
            _database.GetUserPersons(request.UserId).ToList()));
    }
}

/// <summary>Replaces a user's camera and person assignments.</summary>
[RequiresRole(AccessControl.Admin)]
public record SaveUserScopeCommand(
    int UserId,
    IReadOnlyCollection<string> CameraNames,
    IReadOnlyCollection<int> PersonIds,
    string? PerformedBy = null) : IRequest<bool>, IAuthorizedRequest;

public class SaveUserScopeCommandHandler : IRequestHandler<SaveUserScopeCommand, bool>
{
    private readonly IFaceDatabase _database;

    public SaveUserScopeCommandHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<bool> Handle(SaveUserScopeCommand request, CancellationToken cancellationToken)
    {
        var camerasBefore = _database.GetUserCameras(request.UserId).ToList();
        var personsBefore = _database.GetUserPersons(request.UserId).ToList();

        _database.SetUserCameras(request.UserId, request.CameraNames);
        _database.SetUserPersons(request.UserId, request.PersonIds);

        var target = _database.GetUsers().FirstOrDefault(u => u.Id == request.UserId);
        _database.SaveAuditEntry(new AuditEntry
        {
            Username = request.PerformedBy ?? "system",
            Action = "ScopeChanged",
            Target = target?.Username ?? $"user #{request.UserId}",
            Details = ScopeDetails(camerasBefore, request.CameraNames, personsBefore, request.PersonIds)
        });

        return Task.FromResult(true);
    }

    /// <summary>Which camera names and person ids were added and removed.</summary>
    internal static string ScopeDetails(
        IEnumerable<string> camerasBefore,
        IEnumerable<string> camerasAfter,
        IEnumerable<int> personsBefore,
        IEnumerable<int> personsAfter)
    {
        static string List<T>(IEnumerable<T> items) => "[" + string.Join(", ", items) + "]";

        var cb = camerasBefore.ToHashSet(StringComparer.Ordinal);
        var ca = camerasAfter.ToHashSet(StringComparer.Ordinal);
        var pb = personsBefore.ToHashSet();
        var pa = personsAfter.ToHashSet();

        return $"cameras +{List(ca.Except(cb).Order(StringComparer.Ordinal))} -{List(cb.Except(ca).Order(StringComparer.Ordinal))}; " +
               $"persons +{List(pa.Except(pb).Order())} -{List(pb.Except(pa).Order())}; " +
               $"now {ca.Count} camera(s), {pa.Count} person(s)";
    }
}
