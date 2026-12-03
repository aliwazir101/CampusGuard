using CampusGuard.Core.Domain.Entities;
using CampusGuard.VisionWorker.Pipeline;

namespace CampusGuard.Tests;

public class PlateIdentityResolverTests
{
    private static readonly DateTime Now =
        new(2026, 7, 25, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void UnknownPlate_RemainsRaw()
    {
        PlateIdentityResolution result = Resolve("BOE469");

        Assert.Equal(PlateIdentityResolutionStatus.Unchanged, result.Status);
        Assert.Equal("BOE469", result.ResolvedPlate);
    }

    [Fact]
    public void ExactRegisteredPlate_WinsWithoutCorrection()
    {
        PlateIdentityResolution result = Resolve(
            "BOE469",
            vehicles: new[] { Vehicle("BOE469") });

        Assert.Equal(PlateIdentityResolutionStatus.ExactKnown, result.Status);
        Assert.Equal("BOE469", result.ResolvedPlate);
    }

    [Fact]
    public void UniqueOToQConfusion_ResolvesToRegisteredPlate()
    {
        PlateIdentityResolution result = Resolve(
            "BOE469",
            vehicles: new[] { Vehicle("BQE469") });

        Assert.True(result.WasResolved);
        Assert.Equal("BQE469", result.ResolvedPlate);
        Assert.Contains("O/Q", result.Reason);
    }

    [Fact]
    public void UniqueQToOConfusion_ResolvesSymmetrically()
    {
        PlateIdentityResolution result = Resolve(
            "BQE469",
            vehicles: new[] { Vehicle("BOE469") });

        Assert.True(result.WasResolved);
        Assert.Equal("BOE469", result.ResolvedPlate);
    }

    [Fact]
    public void UniqueWatchlistCandidate_CanResolveIdentity()
    {
        PlateIdentityResolution result = Resolve(
            "BOE469",
            watchlist: new[] { Watch("BQE469") });

        Assert.True(result.WasResolved);
        Assert.Equal("BQE469", result.ResolvedPlate);
        Assert.Equal("Plate watchlist", result.Source);
    }

    [Fact]
    public void MultipleAuthoritativeCandidates_RemainAmbiguousAndRaw()
    {
        PlateIdentityResolution result = Resolve(
            "BOE469",
            vehicles: new[]
            {
                Vehicle("BQE469"),
                Vehicle("B0E469")
            });

        Assert.Equal(PlateIdentityResolutionStatus.Ambiguous, result.Status);
        Assert.Equal("BOE469", result.ResolvedPlate);
        Assert.Equal(2, result.Candidates.Count);
    }

    [Fact]
    public void NonConfusionSubstitution_IsNeverAutoCorrected()
    {
        PlateIdentityResolution result = Resolve(
            "BOE469",
            vehicles: new[] { Vehicle("BKE469") });

        Assert.Equal(PlateIdentityResolutionStatus.Unchanged, result.Status);
        Assert.Equal("BOE469", result.ResolvedPlate);
    }

    [Fact]
    public void InactiveRegistration_IsNotAnAuthoritativeCorrection()
    {
        RegisteredVehicle inactive = Vehicle("BQE469");
        inactive.Status = "Inactive";

        PlateIdentityResolution result = Resolve(
            "BOE469",
            vehicles: new[] { inactive });

        Assert.Equal(PlateIdentityResolutionStatus.Unchanged, result.Status);
    }

    [Fact]
    public void ExpiredRegistration_IsNotAnAuthoritativeCorrection()
    {
        RegisteredVehicle expired = Vehicle("BQE469");
        expired.ValidUntilUtc = Now.AddDays(-1);

        PlateIdentityResolution result = Resolve(
            "BOE469",
            vehicles: new[] { expired });

        Assert.Equal(PlateIdentityResolutionStatus.Unchanged, result.Status);
    }

    [Fact]
    public void FormattingIsNormalizedBeforeSafeResolution()
    {
        PlateIdentityResolution result = Resolve(
            " boe-469 ",
            vehicles: new[] { Vehicle("BQE-469") });

        Assert.True(result.WasResolved);
        Assert.Equal("BOE469", result.RawPlate);
        Assert.Equal("BQE469", result.ResolvedPlate);
    }

    private static PlateIdentityResolution Resolve(
        string raw,
        IEnumerable<RegisteredVehicle>? vehicles = null,
        IEnumerable<PlateWatchEntry>? watchlist = null) =>
        PlateIdentityResolver.Resolve(
            raw,
            vehicles ?? Enumerable.Empty<RegisteredVehicle>(),
            watchlist ?? Enumerable.Empty<PlateWatchEntry>(),
            Now);

    private static RegisteredVehicle Vehicle(string plate) =>
        new()
        {
            Plate = plate,
            PlateKey = plate,
            Status = "Active",
            ValidFromUtc = Now.AddYears(-1),
            ValidUntilUtc = Now.AddYears(1)
        };

    private static PlateWatchEntry Watch(string plate) =>
        new()
        {
            Plate = plate,
            PlateKey = plate,
            Category = "Blacklist"
        };
}
