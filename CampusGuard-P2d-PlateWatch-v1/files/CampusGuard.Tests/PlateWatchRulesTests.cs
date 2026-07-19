using CampusGuard.Core.Application.Vehicles;

namespace CampusGuard.Tests;

/// <summary>
/// PlateWatchRules is the ONE normalizer/validator shared by the web
/// commands and the worker's watchlist service - these tests pin the
/// behavior both sides depend on ("LEB-5700", "leb 5700" and "LEB5700"
/// must always collapse to the same key).
/// </summary>
public class PlateWatchRulesTests
{
    [Theory]
    [InlineData("LEB-5700", "LEB5700")]
    [InlineData("leb 5700", "LEB5700")]
    [InlineData("LEB5700", "LEB5700")]
    [InlineData("  ab-12.cd ", "AB12CD")]
    [InlineData("cap 8497", "CAP8497")]
    [InlineData("", "")]
    [InlineData(null, "")]
    [InlineData("--!!..", "")]
    public void Normalize_CollapsesToLettersAndDigitsUpperCase(string? input, string expected)
        => Assert.Equal(expected, PlateWatchRules.Normalize(input));

    [Theory]
    [InlineData("VIP", "VIP")]
    [InlineData("vip", "VIP")]
    [InlineData(" blacklist ", "Blacklist")]
    [InlineData("BLACKLIST", "Blacklist")]
    [InlineData("Normal", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void CanonicalCategory_MapsKnownCategoriesCaseInsensitively(string? input, string? expected)
        => Assert.Equal(expected, PlateWatchRules.CanonicalCategory(input));

    [Fact]
    public void Validate_AcceptsAValidEntry()
        => Assert.Null(PlateWatchRules.Validate("LEB-5700", "vip"));

    [Theory]
    [InlineData("", "VIP")]
    [InlineData("   ", "VIP")]
    [InlineData("--!!", "VIP")]
    public void Validate_RejectsPlatesWithoutLettersOrDigits(string plate, string category)
        => Assert.NotNull(PlateWatchRules.Validate(plate, category));

    [Theory]
    [InlineData("LEB5700", "Normal")]
    [InlineData("LEB5700", "")]
    [InlineData("LEB5700", null)]
    public void Validate_RejectsUnknownCategories(string plate, string? category)
        => Assert.NotNull(PlateWatchRules.Validate(plate, category));

    [Fact]
    public void Categories_AreExactlyVipAndBlacklist()
    {
        Assert.Equal(2, PlateWatchRules.Categories.Length);
        Assert.Contains(PlateWatchRules.Vip, PlateWatchRules.Categories);
        Assert.Contains(PlateWatchRules.Blacklist, PlateWatchRules.Categories);
    }
}
