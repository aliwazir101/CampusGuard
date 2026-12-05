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
/// Resolves the current user's role and scope once per Blazor circuit
/// (registered AddScoped) and caches it - pages call GetAsync() at init and
/// pass the scope into their queries. SEC-1 D16: the role comes from the
/// DATABASE (ICurrentActor), not the cookie claim; an account the database
/// no longer backs (deactivated, removed, password changed) is a Viewer with
/// an empty scope. The cache is dropped when the circuit's authentication
/// state changes; the revalidating provider ends a circuit within a minute
/// of its account changing.
/// </summary>
public class CurrentUserScopeService : IDisposable
{
    private readonly AuthenticationStateProvider _auth;
    private readonly IMediator _mediator;
    private readonly ICurrentActor _actor;
    private CurrentUserContext? _cached;

    public CurrentUserScopeService(AuthenticationStateProvider auth, IMediator mediator, ICurrentActor actor)
    {
        _auth = auth;
        _mediator = mediator;
        _actor = actor;
        _auth.AuthenticationStateChanged += OnAuthenticationStateChanged;
    }

    public async Task<CurrentUserContext> GetAsync()
    {
        if (_cached != null)
            return _cached;

        var actor = await _actor.GetAsync();

        if (string.IsNullOrEmpty(actor.Username) || string.IsNullOrEmpty(actor.Role))
            return _cached = new CurrentUserContext(actor.Username, AccessControl.Viewer, UserScope.Empty);

        var scope = await _mediator.Send(new GetUserScopeQuery(actor.Username));

        return _cached = new CurrentUserContext(actor.Username, actor.Role, scope);
    }

    /// <summary>
    /// The scope for ONE live event (OPS-2 D17, LiveEventFeed): read from the database
    /// each time, never from the per-circuit cache, so a changed role, scope or active
    /// flag applies at the next event. An account the database no longer backs gets
    /// null: nothing is delivered.
    /// </summary>
    public async Task<UserScope?> ReadLiveScopeAsync(CancellationToken cancellationToken)
    {
        var actor = await _actor.GetAsync(cancellationToken);
        if (string.IsNullOrEmpty(actor.Username) || string.IsNullOrEmpty(actor.Role) || actor.PasswordChangePending)
            return null;

        return await _mediator.Send(new GetUserScopeQuery(actor.Username), cancellationToken);
    }

    public void Invalidate() => _cached = null;

    private void OnAuthenticationStateChanged(Task<AuthenticationState> state) => _cached = null;

    public void Dispose() => _auth.AuthenticationStateChanged -= OnAuthenticationStateChanged;
}
