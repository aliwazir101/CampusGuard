using CampusGuard.Core.Application.Search;

namespace CampusGuard.Tests;

/// <summary>
/// SearchMatch is the case- and separator-insensitive matcher behind the
/// global search box. These tests pin the folding ("LEB-5700" ->
/// "leb5700") and the substring rule both the query and the dropdown
/// rely on.
/// </summary>
public class SearchMatchTests
{
    [Theory]
    [InlineData("LEB-5700", "leb5700")]
    [InlineData("Dr. Ali Khan", "dralikhan")]
    [InlineData("  CAP 8497 ", "cap8497")]
    [InlineData("Card_1", "card1")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Fold_LowercasesAndStripsSeparators(string? input, string expected)
        => Assert.Equal(expected, SearchMatch.Fold(input));

    [Theory]
    [InlineData("Dr. Ali Khan", "ali", true)]
    [InlineData("Dr. Ali Khan", "khan", true)]
    [InlineData("LEB-5700", "leb 5700", true)]     // needle folded by caller
    [InlineData("LEB-5700", "5700", true)]
    [InlineData("Dr. Ali Khan", "zzz", false)]
    [InlineData("anything", "", false)]            // empty needle never matches
    public void Contains_MatchesFoldedSubstring(string haystack, string rawNeedle, bool expected)
        => Assert.Equal(expected, SearchMatch.Contains(haystack, SearchMatch.Fold(rawNeedle)));

    [Fact]
    public void Contains_IsSeparatorInsensitiveOnBothSides()
    {
        // "LEB 5700" typed against a stored "LEB-5700" plate must match.
        Assert.True(SearchMatch.Contains("LEB-5700", SearchMatch.Fold("LEB 5700")));
    }

    [Fact]
    public void Fold_SingleCharSurvives()
        => Assert.Equal("a", SearchMatch.Fold("A!"));

    // --- deep-link URL builder ---

    [Fact]
    public void PersonUrl_UsesRegistrationNumberWhenPresent()
        => Assert.Equal("/persons?q=KUST-4972", SearchLinks.PersonUrl("KUST-4972", "Dr. Ali Khan"));

    [Fact]
    public void PersonUrl_FallsBackToNameWhenNoRegNo()
        => Assert.Equal("/persons?q=Dr.%20Ali%20Khan", SearchLinks.PersonUrl("", "Dr. Ali Khan"));

    [Fact]
    public void PersonUrl_FallsBackToNameWhenRegNoWhitespace()
        => Assert.Equal("/persons?q=Ali", SearchLinks.PersonUrl("   ", "Ali"));

    [Fact]
    public void PersonUrl_EscapesReservedCharacters()
    {
        // '&' would otherwise split the query string; it must be escaped.
        var url = SearchLinks.PersonUrl("A&B/2026", null);
        Assert.StartsWith("/persons?q=", url);
        Assert.DoesNotContain("&B", url);
        Assert.Contains("%26", url);
    }

    [Fact]
    public void CredentialUrl_TargetsCredentialsPage()
        => Assert.Equal("/credentials?q=CARD-0007", SearchLinks.CredentialUrl("CARD-0007"));

    [Fact]
    public void CredentialUrl_EscapesReservedCharacters()
        => Assert.Equal("/credentials?q=04%20A2", SearchLinks.CredentialUrl("04 A2"));

    [Fact]
    public void CameraUrl_TargetsCamerasPage()
        => Assert.Equal("/cameras?q=Lobby%20Dome", SearchLinks.CameraUrl("Lobby Dome"));

    [Fact]
    public void CameraUrl_HandlesNull()
        => Assert.Equal("/cameras?q=", SearchLinks.CameraUrl(null));
}
