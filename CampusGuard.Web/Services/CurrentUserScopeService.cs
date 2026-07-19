using System.Security.Claims;
using CampusGuard.Core.Application.Common;
using CampusGuard.Core.Application.Users;
using Microsoft.AspNetCore.Components.Authorization;

namespace CampusGuard.Web.Services;

/// <summary>
/// Who is looking at this Blazor circuit, and what may they see.
/// Admin = Main Control Room (unscoped); Operator = Sub Control Room
/// (scoped, can manage own data); Viewer = scoped read-only.
/// </summary>
public sealed record CurrentUserContext(string Username, string Role, UserScope Scope)
{
    public bool IsAdmin => AccessControl.IsAdmin(Role);
    public bool IsViewer => AccessControl.IsReadOnly(Role);
    public bool CanManage => AccessControl.CanManage(Role);
}

/// <summary>
/// Resolves the current user's scope once per Blazor circuit (registered
/// AddScoped) and caches it - pages call GetAsync() at init and pass the
/// scope into their queries. Assignment changes made by an admin apply
/// on the scoped user's next page load / circuit.
/// </summary>
public class CurrentUserScopeService
{
    private readonly AuthenticationStateProvider _auth;
    private readonly IMediator _mediator;
    private CurrentUserContext? _cached;

    public CurrentUserScopeService(AuthenticationStateProvider auth, IMediator mediator)
    {
        _auth = auth;
        _mediator = mediator;
    }

    public async Task<CurrentUserContext> GetAsync()
    {
        if (_cached != null)
            return _cached;

        var state = await _auth.GetAuthenticationStateAsync();
        var user = state.User;

        if (user.Identity?.IsAuthenticated != true)
            return _cached = new CurrentUserContext("", "Viewer", UserScope.Empty);

        string username = user.Identity.Name ?? "";
        string role = user.FindFirst(ClaimTypes.Role)?.Value ?? "Viewer";

        var scope = await _mediator.Send(new GetUserScopeQuery(username));

        return _cached = new CurrentUserContext(username, role, scope);
    }

    public void Invalidate() => _cached = null;
}
