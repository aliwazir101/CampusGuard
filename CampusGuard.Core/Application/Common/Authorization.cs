using System.Collections.Concurrent;
using System.Reflection;
using CampusGuard.Core.Application.Audit;
using CampusGuard.Core.Application.Users;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Core.Domain.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CampusGuard.Core.Application.Common;

// ---------------------------------------------------------------------------
// SEC-1 3a: server-side role enforcement for commands. A request that a
// signed-in account sends from the dashboard implements IAuthorizedRequest
// and names its minimum role with [RequiresRole]. AuthorizationBehavior runs
// right before the handler and refuses the request unless the acting account,
// read from the DATABASE at send time (never from the cookie or a page field),
// exists, is active, has no pending forced password change and holds that
// role. Refusals throw AccessDeniedException and write an AccessDenied audit
// row. The worker acts as SystemActor; a host that registers no actor refuses
// every authorized request (fail closed).
// ---------------------------------------------------------------------------

/// <summary>A request only a signed-in account with the role named by <see cref="RequiresRoleAttribute"/> may send.</summary>
public interface IAuthorizedRequest { }

/// <summary>
/// SEC-1 3b (D13): a request that acts on one control room's data. After the
/// role check, AuthorizationBehavior asks it whether its targets are inside
/// the acting account's scope (Admin and the worker are unscoped). The rules
/// live in <see cref="ScopeRules"/>; a missing target is outside the scope.
/// </summary>
public interface IScopedRequest : IAuthorizedRequest
{
    bool IsInScope(RequestScope scope);
}

/// <summary>
/// A request whose handler also takes a caller-supplied role (the incident
/// commands). The behavior refuses one that claims more than the actor holds.
/// </summary>
public interface IActorRoleRequest
{
    string ActorRole { get; }
}

/// <summary>
/// The minimum role for an <see cref="IAuthorizedRequest"/>:
/// <see cref="AccessControl.Operator"/> = Admin or Operator (scoped management),
/// <see cref="AccessControl.Admin"/> = Admin only.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class RequiresRoleAttribute : Attribute
{
    public RequiresRoleAttribute(string role) => Role = role;

    public string Role { get; }
}

/// <summary>The account a command runs for, as the database knows it right now.</summary>
public sealed record CurrentActor(
    string Username,
    string Role,
    bool IsSystem = false,
    bool PasswordChangePending = false)
{
    public static CurrentActor Anonymous { get; } = new("", "");

    /// <summary>The worker's own background work (never registered in the Web).</summary>
    public static CurrentActor System { get; } = new("system", AccessControl.Admin, IsSystem: true);
}

/// <summary>Resolves the acting account for the current call (DB-backed in the Web).</summary>
public interface ICurrentActor
{
    Task<CurrentActor> GetAsync(CancellationToken cancellationToken = default);
}

/// <summary>The worker's actor: background pipeline work, no signed-in user.</summary>
public sealed class SystemActor : ICurrentActor
{
    public Task<CurrentActor> GetAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(CurrentActor.System);
}

/// <summary>Default when a host registers no actor: nobody, so authorized requests are refused.</summary>
public sealed class NoCurrentActor : ICurrentActor
{
    public Task<CurrentActor> GetAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(CurrentActor.Anonymous);
}

/// <summary>Thrown when the acting account may not perform a request.</summary>
public sealed class AccessDeniedException : UnauthorizedAccessException
{
    public AccessDeniedException(string requestName, string reason)
        : base($"Access denied: {requestName} ({reason}).")
    {
        RequestName = requestName;
        Reason = reason;
    }

    public string RequestName { get; }

    public string Reason { get; }
}

public static class RequestAuthorization
{
    private static readonly ConcurrentDictionary<Type, string?> RequiredRoles = new();

    /// <summary>
    /// The minimum role for a request type, or null when the type is not an
    /// <see cref="IAuthorizedRequest"/>. An authorized request without
    /// [RequiresRole] is treated as Admin-only (fail closed).
    /// </summary>
    public static string? RequiredRole(Type requestType) =>
        RequiredRoles.GetOrAdd(requestType, static t =>
            typeof(IAuthorizedRequest).IsAssignableFrom(t)
                ? t.GetCustomAttribute<RequiresRoleAttribute>(inherit: false)?.Role ?? AccessControl.Admin
                : null);

    /// <summary>Admin outranks Operator; Viewer and unknown roles rank lowest.</summary>
    public static int Rank(string? role) =>
        AccessControl.IsAdmin(role) ? 2 : AccessControl.CanManage(role) ? 1 : 0;

    /// <summary>Why <paramref name="actor"/> may not send <paramref name="request"/>, or null when it may.</summary>
    public static string? DenialReason(object request, CurrentActor actor)
    {
        string? required = RequiredRole(request.GetType());
        if (required == null || actor.IsSystem)
            return null;

        if (string.IsNullOrEmpty(actor.Username) || string.IsNullOrEmpty(actor.Role))
            return $"requires {required}; no active account";

        if (actor.PasswordChangePending)
            return $"requires {required}; password change pending";

        if (Rank(actor.Role) < Math.Max(1, Rank(required)))
            return $"requires {required}; role {actor.Role}";

        if (request is IActorRoleRequest claimed && Rank(claimed.ActorRole) > Rank(actor.Role))
            return $"claimed role {claimed.ActorRole}; role {actor.Role}";

        return null;
    }

    public const string OutOfScope = "outside the account's control-room scope";

    /// <summary>
    /// The scope step (after <see cref="DenialReason"/> passed): null when the
    /// request is not scoped, the actor is the worker or an Admin, or every
    /// target is inside the actor's scope as the database holds it now.
    /// </summary>
    public static string? ScopeDenialReason(object request, CurrentActor actor, IFaceDatabase? database)
    {
        if (request is not IScopedRequest scoped || actor.IsSystem || AccessControl.IsAdmin(actor.Role))
            return null;

        if (database == null)
            return OutOfScope + "; no database";

        var scope = ScopeRules.ForUsername(database, actor.Username);
        if (scope.IsUnscoped)
            return null;

        return scoped.IsInScope(new RequestScope(database, scope)) ? null : OutOfScope;
    }

    /// <summary>
    /// The first positive integer id on the request (or on its first DTO), for
    /// the audit row. Only numbers are ever read, never strings.
    /// </summary>
    public static string? TargetId(object request)
    {
        var properties = request.GetType()
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0)
            .ToList();

        foreach (var property in properties.Where(p => p.Name.EndsWith("Id", StringComparison.Ordinal)))
        {
            string? id = PositiveId(property.GetValue(request));
            if (id != null)
                return $"{property.Name}={id}";
        }

        foreach (var property in properties.Where(p =>
                     p.PropertyType.IsClass && p.PropertyType != typeof(string)))
        {
            object? inner = property.GetValue(request);
            var idProperty = inner?.GetType().GetProperty("Id", BindingFlags.Public | BindingFlags.Instance);
            string? id = idProperty == null ? null : PositiveId(idProperty.GetValue(inner));
            if (id != null)
                return $"{property.Name}.Id={id}";
        }

        return null;
    }

    private static string? PositiveId(object? value) => value switch
    {
        int i when i > 0 => i.ToString(System.Globalization.CultureInfo.InvariantCulture),
        long l when l > 0 => l.ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => null
    };
}

/// <summary>
/// Innermost pipeline step: refuses an <see cref="IAuthorizedRequest"/> the
/// current actor may not send. Services are resolved only for authorized
/// requests, so pipeline commands sent from root-scoped hosts are unaffected.
/// </summary>
public sealed class AuthorizationBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private readonly IServiceProvider _services;
    private readonly ILogger<AuthorizationBehavior<TRequest, TResponse>> _logger;

    public AuthorizationBehavior(
        IServiceProvider services,
        ILogger<AuthorizationBehavior<TRequest, TResponse>> logger)
    {
        _services = services;
        _logger = logger;
    }

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        if (RequestAuthorization.RequiredRole(request.GetType()) == null)
            return await next();

        CurrentActor actor;
        try
        {
            var source = _services.GetService<ICurrentActor>();
            actor = source == null
                ? CurrentActor.Anonymous
                : await source.GetAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                "Could not resolve the acting account for {Request} ({ErrorType}); refused.",
                request.GetType().Name, ex.GetType().Name);
            actor = CurrentActor.Anonymous;
        }

        string? reason = RequestAuthorization.DenialReason(request, actor);
        if (reason == null)
        {
            try
            {
                reason = RequestAuthorization.ScopeDenialReason(
                    request, actor, _services.GetService<IFaceDatabase>());
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(
                    "Scope check for {Request} failed ({ErrorType}); refused.",
                    request.GetType().Name, ex.GetType().Name);
                reason = RequestAuthorization.OutOfScope + "; scope check failed";
            }
        }

        if (reason == null)
            return await next();

        string requestName = request.GetType().Name;
        string who = string.IsNullOrEmpty(actor.Username) ? "(anonymous)" : actor.Username;
        _logger.LogWarning("Access denied: {Request} for {Username} ({Reason}).", requestName, who, reason);

        try
        {
            string? target = RequestAuthorization.TargetId(request);
            _services.GetService<IFaceDatabase>()?.SaveAuditEntry(new AuditEntry
            {
                Username = who,
                Action = AuditActions.AccessDenied,
                Target = target == null ? requestName : $"{requestName} {target}",
                Details = reason
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Could not audit an access denial ({ErrorType}).", ex.GetType().Name);
        }

        throw new AccessDeniedException(requestName, reason);
    }
}
