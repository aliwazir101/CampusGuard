using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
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

public record GetUserByUsernameQuery(string Username) : IRequest<User?>;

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

public record SaveUserCommand(User User) : IRequest<int>;

public class SaveUserCommandHandler : IRequestHandler<SaveUserCommand, int>
{
    private readonly IFaceDatabase _database;

    public SaveUserCommandHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<int> Handle(SaveUserCommand request, CancellationToken cancellationToken)
    {
        int id = _database.SaveUser(request.User);
        return Task.FromResult(id);
    }
}

public record DeleteUserCommand(int Id) : IRequest<bool>;

public class DeleteUserCommandHandler : IRequestHandler<DeleteUserCommand, bool>
{
    private readonly IFaceDatabase _database;

    public DeleteUserCommandHandler(IFaceDatabase database)
    {
        _database = database;
    }

    public Task<bool> Handle(DeleteUserCommand request, CancellationToken cancellationToken)
    {
        _database.DeleteUser(request.Id);
        return Task.FromResult(true);
    }
}
