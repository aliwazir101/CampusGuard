using CampusGuard.Core.Application.Vehicles;

namespace CampusGuard.Tests;

public class RegisteredVehicleRulesTests
{
    [Theory]
    [InlineData("CAP-8497", "CAP8497")]
    [InlineData(" cap 8497 ", "CAP8497")]
    [InlineData("UC-868", "UC868")]
    public void NormalizePlate_UsesSharedAnprKey(
        string input,
        string expected)
    {
        Assert.Equal(
            expected,
            RegisteredVehicleRules.NormalizePlate(input));
    }

    [Theory]
    [InlineData("university", "University")]
    [InlineData("STAFF", "Staff")]
    [InlineData(" student ", "Student")]
    [InlineData("contractor", "Contractor")]
    [InlineData("visitor", "Visitor")]
    [InlineData("Other", null)]
    public void OwnershipType_IsCanonical(
        string input,
        string? expected)
    {
        Assert.Equal(
            expected,
            RegisteredVehicleRules.CanonicalOwnershipType(input));
    }

    [Fact]
    public void Validate_RequiresDepartmentForUniversityVehicle()
    {
        string? result =
            RegisteredVehicleRules.Validate(
                "CAP-8497",
                "University",
                null,
                "",
                "Van",
                DateTime.UtcNow,
                DateTime.UtcNow.AddYears(1),
                "Active",
                "Normal");

        Assert.NotNull(result);
    }

    [Theory]
    [InlineData("Staff")]
    [InlineData("Student")]
    public void Validate_RequiresPersonForPersonalOwnership(
        string ownershipType)
    {
        string? result =
            RegisteredVehicleRules.Validate(
                "CAP-8497",
                ownershipType,
                null,
                "Computer Science",
                "Car",
                DateTime.UtcNow,
                DateTime.UtcNow.AddYears(1),
                "Active",
                "Normal");

        Assert.NotNull(result);
    }

    [Fact]
    public void Validate_AcceptsUniversityVehicle()
    {
        string? result =
            RegisteredVehicleRules.Validate(
                "CAP-8497",
                "University",
                null,
                "Administration",
                "Van",
                DateTime.UtcNow,
                DateTime.UtcNow.AddYears(1),
                "Active",
                "Normal");

        Assert.Null(result);
    }

    [Fact]
    public void EffectiveStatus_ExpiresOnlyAnActivePastVehicle()
    {
        DateTime now = new(2026, 7, 24, 0, 0, 0, DateTimeKind.Utc);

        Assert.Equal(
            "Expired",
            RegisteredVehicleRules.EffectiveStatus(
                new RegisteredVehicleSnapshot(
                    "Active",
                    now.AddDays(-1)),
                now));

        Assert.Equal(
            "Suspended",
            RegisteredVehicleRules.EffectiveStatus(
                new RegisteredVehicleSnapshot(
                    "Suspended",
                    now.AddDays(-1)),
                now));
    }
}
