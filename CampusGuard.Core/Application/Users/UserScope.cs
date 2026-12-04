namespace CampusGuard.Core.Application.Users;

/// <summary>
/// The data visibility of one dashboard user. Admin (Main Control Room)
/// is unscoped and sees everything; Operator/Viewer (Sub Control Room)
/// see the UNION of their assigned cameras and assigned persons: an
/// access event is visible when its camera is assigned OR its person is
/// assigned. Plate events carry no person link, so they scope by camera
/// only. Camera names compare case-insensitively because CameraId on
/// events is a free-text copy of the camera's display name.
/// </summary>
public sealed class UserScope
{
    /// <summary>Sees everything (Admin / Main Control Room).</summary>
    public static readonly UserScope Unscoped =
        new(true, Array.Empty<string>(), Array.Empty<int>());

    /// <summary>
    /// Sees nothing - the fail-closed fallback for unknown or inactive
    /// users, and for scoped users with no assignments yet.
    /// </summary>
    public static readonly UserScope Empty =
        new(false, Array.Empty<string>(), Array.Empty<int>());

    public bool IsUnscoped { get; }
    public HashSet<string> CameraNames { get; }
    public HashSet<int> PersonIds { get; }

    /// <summary>
    /// The account this scope belongs to (SEC-1 3b: incidents the account
    /// created stay in its scope). Null for the shared Unscoped/Empty scopes.
    /// </summary>
    public string? Username { get; }

    public UserScope(bool isUnscoped, IEnumerable<string> cameraNames, IEnumerable<int> personIds,
        string? username = null)
    {
        IsUnscoped = isUnscoped;
        CameraNames = new HashSet<string>(cameraNames, StringComparer.OrdinalIgnoreCase);
        PersonIds = new HashSet<int>(personIds);
        Username = string.IsNullOrWhiteSpace(username) ? null : username.Trim();
    }

    public bool AllowsCamera(string cameraName) =>
        IsUnscoped || CameraNames.Contains(cameraName);

    public bool AllowsPerson(int? personId) =>
        IsUnscoped || (personId.HasValue && PersonIds.Contains(personId.Value));

    /// <summary>UNION rule: assigned camera OR assigned person.</summary>
    public bool AllowsAccessEvent(string cameraName, int? personId) =>
        IsUnscoped ||
        CameraNames.Contains(cameraName) ||
        (personId.HasValue && PersonIds.Contains(personId.Value));

    /// <summary>Plate events have no person link: camera-only.</summary>
    public bool AllowsPlateEvent(string cameraName) => AllowsCamera(cameraName);
}
