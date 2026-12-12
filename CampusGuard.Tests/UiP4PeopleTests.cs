using System.Text.RegularExpressions;
using CampusGuard.Core.Domain.Persistence;
using CampusGuard.Web.Components.Common;
using CampusGuard.Web.Components.Pages;
using CampusGuard.Web.Components.UI;

namespace CampusGuard.Tests;

/// <summary>
/// UI-PLAN P4, the owner's People notes (2026-12-12): right after a save, a
/// person whose photo files exist but whose face templates are not made yet
/// reads "Photo saved \u00b7 getting ready (about a minute)" in a neutral tone;
/// "No photo" stays for a person with no photo file at all. The Photos tab's
/// tile date leaves out the current year so it stays on one line.
/// </summary>
public class UiP4PeopleTests
{
    private static readonly DateTime Now = new(2026, 12, 12, 8, 0, 0, DateTimeKind.Utc);

    private static PersonPageRow Row(int photos) =>
        new(7, "STF-0042", "Sana Test", "Staff", "Active", Now.AddDays(-1), Now.AddYears(1), Now.AddDays(-1), photos, "Normal");

    [Fact]
    public void SavedPhotoFiles_WithoutATemplate_AreGettingReady_InANeutralTone()
    {
        Assert.Equal("Photo saved \u00b7 getting ready (about a minute)", PeopleView.GettingReady);

        var ready = PeopleView.Notes(Row(0), Now, photoFiles: 2)[0];
        Assert.Equal(new PeopleNote(Tone.Neutral, PeopleView.GettingReady), ready);
        Assert.True(PeopleView.IsGettingReady(Row(0), 2));

        // No photo file at all: the amber "add a photo" line, as before.
        var none = PeopleView.Notes(Row(0), Now, photoFiles: 0)[0];
        Assert.Equal(Tone.Warning, none.Tone);
        Assert.StartsWith("Add at least one photo.", none.Words);
        Assert.False(PeopleView.IsGettingReady(Row(0), 0));

        // Once there are templates the files no longer matter.
        Assert.Equal(new PeopleNote(Tone.Success, "Ready for recognition."), PeopleView.Notes(Row(3), Now, photoFiles: 3)[0]);
        Assert.False(PeopleView.IsGettingReady(Row(1), 1));
    }

    [Fact]
    public void ThePanel_ReadsThePhotoFiles_OnlyForAPersonWithoutTemplates()
    {
        string page = Source("CampusGuard.Web", "Components", "Pages", "Persons.razor");

        Assert.Matches(new Regex(@"_chosenPhotoFiles = 0;\s*(//[^\n]*\s*)*if \(row\.PhotoCount <= 0\)\s*\{\s*try\s*\{\s*_chosenPhotoFiles = \(await Mediator\.Send\(new GetPersonFaceTemplatesQuery\(\s*row\.Id, Settings\.Value\.ResolveEnrollPath\(\), _ctx\.Scope\)\)\)\.Count;"), page);
        Assert.Contains("PeopleView.Notes(selectedPerson, _nowUtc, _chosenPhotoFiles)", page);
        Assert.Contains("Tabs=\"PeopleView.PanelTabs(PanelPhotoCount(selectedPerson))\"", page);
        Assert.Contains("_chosen?.Id == row.Id ? Math.Max(row.PhotoCount, _chosenPhotoFiles) : row.PhotoCount;", page);

        // The chosen row's cell: neutral "Getting ready" (the whole line in its title), else "No photo".
        Assert.Matches(new Regex(@"@if \(_chosen\?\.Id == row\.Id && PeopleView\.IsGettingReady\(row, _chosenPhotoFiles\)\)\s*\{[\s\S]*?<span title=""@PeopleView\.GettingReady""><StatusBadge Soft=""true"" Tone=""Tone\.Neutral"" Text=""@PeopleView\.GettingReadyShort"" /></span>\s*\}\s*else if \(row\.PhotoCount <= 0\)\s*\{\s*<StatusBadge Soft=""true"" Tone=""Tone\.Warning"" Text=""No photo"" />"), page);
    }

    [Fact]
    public void ATilesDate_LeavesOutTheCurrentYear()
    {
        var thisYear = new DateTime(2026, 12, 11, 9, 30, 0, DateTimeKind.Utc);
        var lastYear = new DateTime(2025, 6, 3, 9, 30, 0, DateTimeKind.Utc);
        var nowLocal = new DateTime(2026, 12, 12, 13, 0, 0, DateTimeKind.Local);

        Assert.Equal("11 Dec", PersonFaceTemplates.DayOf(thisYear, nowLocal));
        Assert.Equal("03 Jun 2025", PersonFaceTemplates.DayOf(lastYear, nowLocal));
        Assert.Null(PersonFaceTemplates.DayOf(null, nowLocal));
    }

    private static string Source(params string[] parts) =>
        File.ReadAllText(Path.Combine([SolutionRoot(), .. parts]));

    private static string SolutionRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "CampusGuard.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("CampusGuard.slnx was not found above the test folder.");
    }
}
