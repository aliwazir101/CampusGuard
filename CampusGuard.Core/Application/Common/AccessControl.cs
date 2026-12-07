namespace CampusGuard.Core.Application.Common;

/// <summary>
/// The role model, in one place. Three roles (spec P0#4):
///   Admin    - full management of everything.
///   Operator - scoped management (may mutate data it is permitted to).
///   Viewer   - strictly read-only; may never perform a mutation.
/// Kept as pure predicates so both the UI (button visibility) and the
/// server-side guards (the real enforcement) share identical logic, and
/// so the rules can be unit-tested without a web host.
/// </summary>
public static class AccessControl
{
    public const string Admin = "Admin";
    public const string Operator = "Operator";
    public const string Viewer = "Viewer";

    /// <summary>Admin or Operator may perform (scoped) mutations.</summary>
    public static bool CanManage(string? role) =>
        string.Equals(role, Admin, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(role, Operator, StringComparison.OrdinalIgnoreCase);

    /// <summary>Only Admin may perform admin-only actions.</summary>
    public static bool IsAdmin(string? role) =>
        string.Equals(role, Admin, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// REC-1 R2: the ONE permission for adding, replacing and removing camera
    /// templates (a face taken from a camera event becomes part of a person's
    /// identity). Admin-only today, for every person. To grant it to a
    /// supervisor role later, change this constant and
    /// <see cref="CanManageCameraTemplates"/> here and nowhere else. A role
    /// below Admin also needs a control-room scope rule on the camera-template
    /// requests (Sec1ScopeTests refuses an Operator-level request without one).
    /// </summary>
    public const string CameraTemplateManager = Admin;

    /// <summary>The same permission as a predicate, for pages (UX only).</summary>
    public static bool CanManageCameraTemplates(string? role) => IsAdmin(role);

    /// <summary>Viewer (and any unknown/blank role) is read-only.</summary>
    public static bool IsReadOnly(string? role) => !CanManage(role);
}
