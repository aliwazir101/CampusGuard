using System.Text.RegularExpressions;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;
using CampusGuard.Web.Components.Common;

namespace CampusGuard.Tests;

/// <summary>
/// UI-PLAN P4 (5.10): the Alerts page's grouped sightings (AlertObservationList)
/// in plain words, each with its snapshot as a small EvidencePicture. The
/// render tests in UnknownAlertGroupingLifecycleTests and
/// ReviewEvidenceRetrievalTests keep the links, the clip, paging and scope.
/// </summary>
public class UiP4AlertsTests
{
    [Fact]
    public void TheGroupedSightings_SpeakPlainly()
    {
        var unknown = new AlertObservation(12, DateTime.UtcNow, "unknown_1.jpg", 5, ObservationAlertPolicy.Unknown, "Review");
        var review = unknown with { Category = ObservationAlertPolicy.Review };

        Assert.Equal("Unknown person", AlertObservationList.WhatOf(unknown));
        Assert.Equal("Identity not confirmed", AlertObservationList.WhatOf(review));
        Assert.Equal("Unknown person", AlertObservationList.WhatOf(unknown with { Decision = "Observed" }));
        Assert.Equal("Unknown person \u00b7 denied", AlertObservationList.WhatOf(unknown with { Decision = "Reject" }));

        string source = Source();
        foreach (string old in new[] { "Observation #", "Evidence reference", "Review/enrollment record", "Preview unavailable", "observations \u00b7", "HH:mm:ss.fff" })
            Assert.DoesNotContain(old, source);
    }

    [Fact]
    public void EachSighting_ShowsItsSnapshot_ThroughTheSharedPicture()
    {
        string source = Source();

        Assert.Contains("<EvidencePicture Small=\"true\" Src=\"@url\"", source);
        Assert.DoesNotContain("<img", source);
        Assert.DoesNotMatch(@"<p[\s>]", source);                          // the older sheets grey every <p>
        Assert.Contains("_loadedAlert == Group.AlertId && _loadedCount == Group.ObservationCount", source);
        Assert.Contains("new GetAlertObservationsQuery(id, _offset, PageSize, (await ScopeService.GetAsync()).Scope)", source);

        foreach (Match match in Regex.Matches(source, "class=\"([^\"@]+)\""))
            foreach (string name in match.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                Assert.Matches("^(aol|is)-[a-z0-9-]+$|^aol$", name);
                foreach (string word in UiClassNameRules.RepaintedWords)
                    Assert.False(name.Contains(word, StringComparison.Ordinal), $"\"{name}\" contains \"{word}\"");
            }
    }

    private static string Source()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "CampusGuard.slnx")))
            directory = directory.Parent;
        string root = directory?.FullName ?? throw new InvalidOperationException("CampusGuard.slnx was not found above the test folder.");
        return File.ReadAllText(Path.Combine(root, "CampusGuard.Web", "Components", "Common", "AlertObservationList.razor"));
    }
}
