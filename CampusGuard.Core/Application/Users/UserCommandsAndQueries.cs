using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Common;

namespace CampusGuard.Core.Application.Users;

public record UserDto(
    int Id,
    string Username,
    string DisplayName,
    string Role,
    bool IsActive,
    bool MustChangePassword,
    DateTime CreatedUtc,
    DateTime? LastLoginUtc
);

public record GetUsersQuery() : IRequest<List<UserDto>>;

public class GetUsersQueryHandler : IRequestHandler<GetUsersQuery, List<UserDto>>
{
    private readonly IFaceDatabase _database;

    public GetUsersQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<List<UserDto>> Handle(GetUsersQuery request, CancellationToken cancellationToken)
    {
        var users = _database.GetUsers()
            .Select(u => new UserDto(u.Id, u.Username, u.DisplayName, u.Role, u.IsActive, u.MustChangePassword, u.CreatedUtc, u.LastLoginUtc))
            .ToList();
        return Task.FromResult(users);
    }
}

[RequiresRole(AccessControl.Admin)]
public record GetUserByUsernameQuery(string Username) : IRequest<User?>, IAuthorizedRequest;

public class GetUserByUsernameQueryHandler : IRequestHandler<GetUserByUsernameQuery, User?>
{
    private readonly IFaceDatabase _database;

    public GetUserByUsernameQueryHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<User?> Handle(GetUserByUsernameQuery request, CancellationToken cancellationToken)
    {
        var user = _database.GetUserByUsername(request.Username);
        return Task.FromResult(user);
    }
}

[RequiresRole(AccessControl.Admin)]
public record SaveUserCommand(User User, string? PerformedBy = null) : IRequest<int>, IAuthorizedRequest;

public class SaveUserCommandHandler : IRequestHandler<SaveUserCommand, int>
{
    private readonly IFaceDatabase _database;

    public SaveUserCommandHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<int> Handle(SaveUserCommand request, CancellationToken cancellationToken)
    {
        bool isNew = request.User.Id == 0;
        var before = isNew ? null : _database.GetUsers().FirstOrDefault(u => u.Id == request.User.Id);
        // Snapshot the fields now: callers may hand in the same object they loaded.
        var old = before == null ? null : new
        {
            before.Role, before.IsActive, before.DisplayName, before.MustChangePassword, before.PasswordHash
        };

        // SEC-1 D16: nobody changes their own role or deactivates themself
        // (with a stale page a deactivated Admin could otherwise re-activate
        // itself, and an Admin could lock out administration by accident).
        if (before != null &&
            !string.IsNullOrWhiteSpace(request.PerformedBy) &&
            string.Equals(before.Username, request.PerformedBy.Trim(), StringComparison.OrdinalIgnoreCase) &&
            (!string.Equals(old!.Role, request.User.Role, StringComparison.OrdinalIgnoreCase) ||
             old.IsActive != request.User.IsActive))
        {
            throw new AccessDeniedException(nameof(SaveUserCommand), "own role or active flag");
        }

        int id = _database.SaveUser(request.User);
        if (id <= 0)
            return Task.FromResult(id);

        foreach (var entry in UserAudit(isNew, old?.Role, old?.IsActive, old?.DisplayName,
                     old?.MustChangePassword, old?.PasswordHash, request.User, request.PerformedBy))
            _database.SaveAuditEntry(entry);

        return Task.FromResult(id);
    }

    /// <summary>
    /// One row per kind of change, so a role change or a deactivation is
    /// findable by its own action name. The password hash is compared, never
    /// written: a changed hash is recorded as "password: changed".
    /// </summary>
    internal static IEnumerable<AuditEntry> UserAudit(
        bool isNew,
        string? oldRole,
        bool? oldActive,
        string? oldDisplayName,
        bool? oldMustChange,
        string? oldHash,
        User after,
        string? performedBy)
    {
        string actor = string.IsNullOrWhiteSpace(performedBy) ? "system" : performedBy.Trim();

        if (isNew || oldRole == null)
        {
            yield return new AuditEntry
            {
                Username = actor,
                Action = "UserCreated",
                Target = after.Username,
                Details = $"role={after.Role}, active={after.IsActive}, mustChangePassword={after.MustChangePassword}"
            };
            yield break;
        }

        string details = AuditText.Changes(
            ("role", oldRole, after.Role),
            ("active", oldActive, after.IsActive),
            ("displayName", oldDisplayName, after.DisplayName),
            ("mustChangePassword", oldMustChange, after.MustChangePassword));
        if (!string.Equals(oldHash, after.PasswordHash, StringComparison.Ordinal))
            details = details == "no field changes" ? "password: changed" : details + "; password: changed";

        bool roleChanged = !string.Equals(oldRole, after.Role, StringComparison.Ordinal);
        bool activeChanged = oldActive != after.IsActive;

        if (roleChanged)
            yield return new AuditEntry
                { Username = actor, Action = AuditActions.UserRoleChanged, Target = after.Username, Details = details };
        if (activeChanged)
            yield return new AuditEntry
            {
                Username = actor,
                Action = after.IsActive ? AuditActions.UserActivated : AuditActions.UserDeactivated,
                Target = after.Username,
                Details = details
            };
        if (!roleChanged && !activeChanged)
            yield return new AuditEntry
                { Username = actor, Action = "UserUpdated", Target = after.Username, Details = details };
    }
}

[RequiresRole(AccessControl.Admin)]
public record DeleteUserCommand(int Id, string? PerformedBy = null) : IRequest<bool>, IAuthorizedRequest;

public class DeleteUserCommandHandler : IRequestHandler<DeleteUserCommand, bool>
{
    private readonly IFaceDatabase _database;

    public DeleteUserCommandHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<bool> Handle(DeleteUserCommand request, CancellationToken cancellationToken)
    {
        var target = _database.GetUsers().FirstOrDefault(u => u.Id == request.Id);
        _database.DeleteUser(request.Id);

        _database.SaveAuditEntry(new AuditEntry
        {
            Username = request.PerformedBy ?? "system",
            Action = "UserDeleted",
            Target = target?.Username ?? $"user #{request.Id}"
        });

        return Task.FromResult(true);
    }
}
