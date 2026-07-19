using CampusGuard.Core.Application.Common;

namespace CampusGuard.Tests;

/// <summary>
/// P0 permission contract (spec P0#4): Viewer is strictly read-only,
/// Operator has scoped management, Admin has full management. These pure
/// predicates back both the UI gating and the server-side mutation guards,
/// so testing them here proves the enforcement rule itself is correct.
/// </summary>
public class AccessControlTests
{
    [Theory] // Viewer - and any unknown/blank role - must never manage (mutate)
    [InlineData("Viewer")]
    [InlineData("viewer")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Guest")]
    public void ReadOnlyRoles_CannotManage(string? role)
    {
        Assert.False(AccessControl.CanManage(role));
        Assert.True(AccessControl.IsReadOnly(role));
        Assert.False(AccessControl.IsAdmin(role));
    }

    [Theory] // Admin and Operator may perform mutations
    [InlineData("Admin")]
    [InlineData("admin")]
    [InlineData("Operator")]
    [InlineData("operator")]
    public void ManagerRoles_CanManage(string role)
    {
        Assert.True(AccessControl.CanManage(role));
        Assert.False(AccessControl.IsReadOnly(role));
    }

    [Theory] // only Admin is admin (Operator is not)
    [InlineData("Admin", true)]
    [InlineData("Operator", false)]
    [InlineData("Viewer", false)]
    public void IsAdmin_OnlyForAdmin(string role, bool expected)
        => Assert.Equal(expected, AccessControl.IsAdmin(role));
}
